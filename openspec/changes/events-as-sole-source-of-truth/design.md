## Context

`Docs/guia-core-bancario.md` fija como principio rector D-00 que el core es un Smart Contract basado en eventos: los eventos son la única verdad, solo decide el aggregate reconstruido desde su stream y las proyecciones son solo de lectura.

Hoy el código lo viola en tres puntos:

1. **Los jobs eligen contratos con `rm_*`.** Siete jobs de `CreditSystem.Application/Job/` obtienen sus candidatos de consultas SQL sobre `rm_loan_summaries`, `rm_payment_history` y las tablas equivalentes del revolvente (`LoanQueryService.cs:240-290,386-422`). Si la proyección va atrasada, o un evento falló al proyectarse, el contrato queda fuera de la corrida sin que nadie lo note. El aggregate se carga después, pero ya no puede corregir un candidato omitido.
2. **La clasificación de riesgo escribe sin evento.** `RiskClassificationJob` calcula la categoría con datos de la proyección y llama a `RiskClassificationRepository.UpdateRiskCategoryAsync`, que hace un `UPDATE` directo sobre `rm_loan_summaries`. La categoría y la provisión no existen en ningún stream; una reconstrucción de proyecciones las borra. El spec `loan-risk-classification` ya exige emitir `LoanRiskCategoryChanged`, y el tipo existe en `Models/LoanRiskCategoryChanged.cs`, pero el código nunca lo emite.
3. **El despachador puede saltarse eventos.** `stored_events.sequence` es `BIGSERIAL`, asignada al hacer el `INSERT`, no al confirmar la transacción. Con transacciones concurrentes, una de `sequence` menor puede confirmarse después de otra de `sequence` mayor. Si el despachador ya leyó la mayor y avanzó el checkpoint, la menor no se proyecta nunca (`PostgresEventStore.cs:296`, `ProjectionDispatcherWorker.cs`).

Restricciones del proyecto: Dapper + Npgsql sin EF Core, sin librerías ni patrones nuevos sin justificación, endpoints delgados, la lógica de negocio en el dominio. Las proyecciones son eventualmente consistentes y así se quedan; lo que cambia es que ninguna decisión depende de ellas.

## Goals / Non-Goals

**Goals:**
- Ningún job ni handler usa `rm_*` para decidir. Los contratos se enumeran desde `event_streams` y cada aggregate decide si la operación le aplica.
- La categoría de riesgo y la provisión viven en el stream del préstamo como evento `LoanRiskCategoryChanged`; el read model solo la refleja.
- El despachador no pierde eventos por huecos de `sequence`.
- Una prueba automática impide que la violación vuelva a aparecer.

**Non-Goals:**
- Corregir la lógica de mora por cuota ni el default automático (C2, C3), que van en `installment-level-delinquency`.
- Quitar `DateTime.UtcNow` de `ApplyEvent` ni introducir fecha contable (C7, D-08), que van en `deterministic-event-replay`. Este cambio sigue pasando fechas como hoy.
- Cambiar la política de clasificación de riesgo o sus porcentajes (C13 en su parte regulatoria; va en `credit-risk-provisioning`).
- Cambiar el esquema de base de datos o el contrato de la API.
- Optimizar el rendimiento de las corridas más allá de medirlo.

## Decisions

### 1. Catálogo de streams como puerto de dominio

Se agrega un puerto `IContractStreamCatalog` en las abstracciones del dominio, con una operación que devuelve los identificadores de los streams de un tipo (`"LoanContract"`, `"RevolvingCredit"`, que ya se escriben en `event_streams.stream_type`). La implementación en Infraestructura consulta `event_streams`, que forma parte del event store, no de las proyecciones.

- **Paginación por cursor** sobre `stream_id`, para no cargar toda la lista en memoria con millones de contratos.
- **El catálogo no filtra por estado.** Entrega todos los streams del tipo; el aggregate decide. Esto es lo que garantiza que un contrato nunca se omita por culpa de una proyección.

**Alternativas descartadas:**
- *Seguir usando `rm_*` pero con una reconciliación posterior.* Mantiene la violación de D-00: la decisión de a quién incluir sigue dependiendo de un dato derivado.
- *Una tabla nueva de "contratos activos" mantenida por los comandos.* Sería otra fuente de verdad paralela, exactamente lo que D-00 prohíbe.
- *Filtrar por estado en el catálogo con una columna nueva en `event_streams`.* Obligaría a cambiar el esquema y a mantener el estado fuera del aggregate. Se reconsidera solo si la medición del punto de riesgo de rendimiento lo exige, con su propia propuesta.

### 2. El aggregate decide si la operación le aplica

Cada job pasa de "consulta candidatos y los procesa" a "enumera streams, carga el aggregate y envía el comando":

- Si el estado del aggregate no admite la operación (por ejemplo `PaidOff`, saldo cero, o ya devengado en el período), el aggregate la ignora de forma **idempotente y sin lanzar excepción**, y el job lo cuenta como "omitido".
- Los errores de dominio inesperados siguen registrándose como hoy.

Para esto el dominio necesita exponer, por cada operación batch, una forma de consulta de aplicabilidad o un resultado explícito. Se prefiere un resultado explícito en el método (`bool`/enum de resultado) en lugar de excepciones de control de flujo, porque hoy `AccrueInterest` lanza `DomainException` ante estados no válidos y el job lo captura como warning (C1). Los comandos existentes de usuario conservan su comportamiento actual.

**Cambios por job:**

| Job | Hoy elige con | Después |
|---|---|---|
| `InterestAccrualJob` | `rm_loan_summaries` (`Active`/`Delinquent`, saldo > 0) | Catálogo `LoanContract`; el aggregate devenga si procede |
| `PaymentMissedJob` | `rm_loan_summaries` + `rm_payment_history` | Catálogo `LoanContract`; el aggregate evalúa su calendario y cuotas |
| `RateAdjustmentJob` | `rm_loan_summaries` (`Variable`, referencia) | Catálogo `LoanContract`; el aggregate ajusta si es de tasa variable |
| `RiskClassificationJob` | `rm_loan_summaries` | Catálogo `LoanContract`; el aggregate clasifica (decisión 3) |
| `RevolvingInterestAccrualJob` | proyección del revolvente | Catálogo `RevolvingCredit` |
| `StatementGenerationJob` | proyección del revolvente | Catálogo `RevolvingCredit` |
| `RevolvingPaymentMissedJob` | proyección del revolvente | Catálogo `RevolvingCredit` |

`PaymentMissedJob` conserva por ahora la fórmula actual de mora; la corrección de fondo (C2, C3) es otro cambio. Lo único que cambia aquí es **quién** decide a quién se evalúa.

### 3. Clasificación de riesgo como decisión del aggregate

`LoanContractAggregate` incorpora una operación de clasificación que recibe la fecha de evaluación (`asOf`) y el clasificador de dominio, y calcula los días de mora como `max(0, asOf - NextPaymentDue)` con la misma fórmula que usaba la consulta, calcula categoría y provisión y, **solo si la categoría cambia** respecto a la del estado, emite `LoanRiskCategoryChanged` con los campos que ya exige el spec (`LoanId`, `PreviousCategory`, `NewCategory`, `DaysOverdue`, `EstimatedProvision`, `ClassifiedAt`, `IsManual`). El estado agrega `RiskCategory` y `EstimatedProvision`, actualizados en `ApplyEvent`.

- `ClassifiedAt` y la fecha del evento llegan como parámetro. No se llama a `DateTime.UtcNow` en `ApplyEvent`, para no agravar C7.
- Un proyector (nuevo o ampliación de `LoanSummaryProjector`) actualiza `risk_category` y `estimated_provision` en `rm_loan_summaries` al recibir el evento, con `UPSERT` idempotente como el resto de proyectores.
- Se elimina `IRiskClassificationRepository.UpdateRiskCategoryAsync` y su implementación. Con ello desaparece el único `UPDATE` directo a un read model fuera de un proyector.
- **Reclasificación manual.** El endpoint `PUT .../risk-category` (`RiskEndpoints.cs`) existe y hoy lee la categoría y el saldo de `rm_loan_summaries`, aplica la regla "solo degradación" en el propio endpoint y escribe con el `UPDATE` directo. Eliminar `UpdateRiskCategoryAsync` lo rompería, y dejarlo violaría D-00 y la regla de endpoints delgados. Por eso entra en este cambio: un comando de Aplicación carga el aggregate, y el aggregate valida que la categoría pedida no mejore la vigente y emite `LoanRiskCategoryChanged` con `IsManual = true`. La provisión se calcula con el saldo del aggregate, no con el de la proyección. El contrato HTTP (códigos 204/400/404/422) no cambia.
- Si la categoría manual coincide con la vigente, no se emite evento (ya está en el spec).

**Alternativa descartada:** emitir el evento desde el job sin pasar por el aggregate. Rompe la regla de que solo el aggregate decide y escribe en su propio stream.

### 4. Despachador que no se salta eventos

El despachador solo debe procesar eventos hasta una posición segura: aquella por debajo de la cual todas las transacciones de escritura ya terminaron.

Se evalúan dos mecanismos y se elige el primero:

1. **Límite seguro con `pg_snapshot_xmin`** (Postgres 13+): al leer, solo se consideran eventos cuyo `xmin` de transacción sea menor que `pg_snapshot_xmin(pg_current_snapshot())`. Requiere guardar el identificador de transacción de cada fila (`xmin` ya está disponible en cualquier tabla de Postgres) y no cambia el esquema. Es de solo lectura.
2. **Espera por antigüedad:** ignorar los eventos de menos de N segundos. Es más simple pero es heurístico: no garantiza nada ante una transacción lenta.

Se elige el límite seguro por `xmin` porque da una garantía real y no agrega columnas. Se verifica antes que la versión de Postgres de Railway lo soporte (ver Preguntas abiertas).

**Eventos que fallan.** Se mantiene lo ya especificado: tras 4 intentos se registra en `projection_failures` y el checkpoint avanza, porque bloquear toda la cola por un evento defectuoso es peor para un read model. Esto es aceptable **precisamente porque** las proyecciones ya no deciden nada (D-00). Lo que cambia es que el fallo permanente nunca se confunde con un hueco: son casos distintos y el spec los separa.

### 5. Prueba de conformidad D-00

Se agregan dos pruebas:

- **Arquitectura (estática).** Una prueba sobre los ensamblados que falla si algún tipo de `CreditSystem.Application` o de los handlers y jobs depende de una interfaz de consulta de lectura (`ILoanQueryService`, `IRevolvingCreditQueryService`) para una operación de comando o de job. Las consultas de la API siguen permitidas. Se implementa con reflexión sobre constructores, sin librería nueva.
- **Reconstrucción (integración).** Con una base de pruebas: se ejecutan comandos, se vacían todas las tablas `rm_*` y los checkpoints, y se repiten los jobs. El resultado de los comandos (eventos emitidos) debe ser el mismo con las proyecciones vacías que con ellas pobladas. Después se reconstruyen las proyecciones y se comparan con el estado previo.

No se ejecutan las pruebas E2E: conectan con la base remota y las corre el usuario.

## Risks / Trade-offs

- **[Rendimiento de las corridas]** Cargar cada aggregate (snapshot + eventos posteriores) cuesta más que una consulta a `rm_*`. → Se mide en el entorno de pruebas con un volumen representativo antes de cerrar la tarea. Si no es aceptable, la mitigación es paralelizar con límite de concurrencia y, solo con propuesta aparte, acelerar con snapshots más frecuentes. No se vuelve a decidir con proyecciones.
- **[Streams terminados siguen en el catálogo]** Los préstamos pagados quedan en `event_streams` para siempre, así que cada corrida los recorre. → Costo creciente en el tiempo. Se mitiga con la medición anterior y se anota como seguimiento (posible índice o marca de cierre del stream en `event_streams`, fuera de este cambio).
- **[Cambio de semántica en `AccrueInterest` y similares]** Pasar de excepción a resultado explícito puede alterar a quienes llaman al método. → Los comandos de usuario conservan su comportamiento actual; el resultado explícito se agrega en un método de uso batch, no se cambia el existente. Las pruebas de dominio actuales deben seguir pasando.
- **[El límite seguro del despachador retrasa la proyección]** Una transacción larga detiene los read models hasta que termina. → Aceptable: son eventualmente consistentes. Se agrega un registro de advertencia cuando el retraso supere un umbral configurable.
- **[Dependencia de la versión de Postgres]** `pg_snapshot_xmin` exige Postgres 13 o superior. → Verificar la versión de producción y de Railway antes de implementar; ver Preguntas abiertas.
- **[Estado de riesgo en el aggregate cambia los snapshots]** Agregar `RiskCategory` y `EstimatedProvision` al estado altera la forma de los snapshots guardados. → Los campos se agregan como opcionales con valor nulo; un snapshot antiguo se deserializa sin ellos y los eventos posteriores completan el estado. Se cubre con una prueba de rehidratación desde un snapshot antiguo.

## Migration Plan

1. Agregar el evento y la operación de clasificación en el dominio, con sus pruebas, sin tocar aún los jobs.
2. Agregar el catálogo de streams y el proyector del evento de riesgo.
3. Migrar los jobs uno por uno al catálogo, empezando por `RiskClassificationJob` (el que además deja de escribir en la proyección). Cada job migra en su propio commit.
4. Corregir el despachador y sus pruebas de integración.
5. Eliminar los métodos de consulta de decisión y `UpdateRiskCategoryAsync`.
6. Activar la prueba de conformidad.

**Datos existentes:** los préstamos ya tienen `risk_category` en `rm_loan_summaries` pero no eventos que lo respalden. Antes de retirar el `UPDATE` directo, la primera corrida del job migrado emite `LoanRiskCategoryChanged` con `PreviousCategory = null` para cada préstamo (el estado del aggregate aún no tiene categoría). Eso es correcto por el spec ("clasificación inicial") y no requiere backfill manual. Si el read model tiene una categoría distinta de la recalculada, gana la recalculada.

**Rollback:** cada paso se revierte con su commit. No hay migraciones de esquema que deshacer. Los eventos `LoanRiskCategoryChanged` ya emitidos permanecen en el stream (los eventos son inmutables); revertir el código solo deja de usarlos, por lo que el deserializador debe seguir reconociendo el tipo.

## Open Questions

- ¿Qué versión de PostgreSQL corre en producción y en Railway? Define si se puede usar `pg_snapshot_xmin` (13+) o hay que usar otra técnica.
- ¿Cuántos streams de cada tipo hay hoy y cuántos se esperan? Se necesita para dimensionar la medición de rendimiento de la decisión 1.
- ¿Los jobs del revolvente tienen hoy una consulta equivalente a la de préstamos, o `RevolvingCreditQueryService` mezcla lectura y decisión de otra forma? Hay que revisarlo al implementar la tarea correspondiente.
- **Revolvente: ¿cuándo está pagado un estado de cuenta?** RESUELTA (2026-11-14, aceptada por el usuario tras consultar al experto): se conserva la regla vigente —un único pago >= pago mínimo, con fecha de negocio (`PaidAt` del evento, no el reloj del servidor) en o antes del vencimiento— pero ahora vive en el aggregate (`RevolvingStatementSettled`, `RevolvingPaymentMissed`, `StatementObligation`). Un estado con mínimo 0 nace cumplido. Un pago tardío nunca lo cumple y no borra un incumplimiento ya registrado. Diferido a un cambio posterior: pagos acumulados, asignación al estado más antiguo, evento de cura, reversos, período de gracia y zona horaria por jurisdicción.

## Hallazgos durante la implementación (violaciones de D-00 fuera del alcance original)

La prueba de arquitectura (tarea 9) encontró dos violaciones que la propuesta no listaba. Quedan registradas como excepciones transitorias explícitas, no corregidas en este cambio:

- **`CreateContractCommandHandler` decide con una proyección.** `ActiveLoansRule` se alimenta de `ILoanQueryService.HasActiveLoansAsync`, que consulta `rm_loan_summaries`. Con la proyección atrasada, un cliente puede obtener un segundo préstamo que la regla debería rechazar. Corregirlo exige conocer los préstamos activos de un cliente sin proyección, cosa que hoy los streams no permiten (`event_streams` no guarda el cliente). Requiere una decisión de diseño propia (por ejemplo un aggregate o índice de eventos por cliente). Cambio sugerido: `customer-active-loans-from-events`.
- **Los consumidores de pagos escriben en `rm_payment_tracking`.** `PaymentTrackingRepository`, `ProcessPaymentConsumer` y `ProcessRevolvingPaymentConsumer` actualizan esa tabla directamente, además del `PaymentTrackingProjector`. Es estado operativo del canal de pagos asíncrono mezclado con un read model. Se corrige junto con `payment-channel-hardening` (C4, C6, C16).

## Medición de tiempos de los jobs (tarea 6.9)

Prueba: `ProjectionReconstructionTests.Benchmark_JobDurations_WithMultipliedStreams` (se activa con `CREDIT_BENCH_COPIES=N`). Copia desechable de la base con los 23 streams reales multiplicados ×100: **2 323 streams, 10 504 eventos**. Base en el homelab (Postgres 16 en contenedor), cliente en un Mac por la red local, un solo hilo, sin snapshots.

| Job | Tiempo | Por stream | Qué incluye |
|---|---|---|---|
| InterestAccrualJob | 158,5 s | ~68 ms | rehidratar + 2 222 escrituras de evento |
| PaymentMissedJob | 55,6 s | ~24 ms | solo rehidratar (0 eventos) |
| RiskClassificationJob | 31,7 s | ~14 ms | solo rehidratar |
| RateAdjustmentJob | 28,5 s | ~12 ms | solo rehidratar |
| Jobs revolventes | no medidos | — | no hay streams revolventes en la base de datos copiada |

Conclusión: el costo es lineal por stream y dominado por viajes a la base (leer eventos de un stream, y un append por evento emitido). Para el volumen actual y el de corto plazo (miles de préstamos) un job nocturno tarda minutos, lo cual es **aceptable**. Extrapolando linealmente, ~100 000 préstamos serían ~3 h solo en devengo, lo que **no** sería aceptable; antes de llegar a ese orden hay que mitigar (snapshots para streams largos, procesar streams en paralelo con límite de concurrencia, y/o consolidar los jobs de solo lectura en una sola pasada por stream). No se implementa ahora (YAGNI), queda como umbral de revisión: reevaluar al superar ~10 000 streams o 15 min por job. Los jobs revolventes comparten el mismo patrón (catálogo + rehidratar) pero su tiempo real queda sin medir hasta tener datos revolventes.
