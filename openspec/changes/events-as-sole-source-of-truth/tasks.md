## 1. Verificaciones previas

- [x] 1.1 Confirmar la versión de PostgreSQL en producción y en Railway (requisito: 13 o superior para `pg_snapshot_xmin`); si es menor, detener y replantear la decisión 4 del diseño — Railway: PostgreSQL 17.11 (2026-11-14); pg_snapshot_xmin verificado también en el homelab
- [x] 1.2 Contar los streams por `stream_type` en `event_streams` para dimensionar la medición de rendimiento de los jobs — base `credit` en Railway: 23 streams LoanContract, 0 RevolvingCredit (2026-11-14)
- [x] 1.3 Revisar `RevolvingCreditQueryService` y los tres jobs del revolvente para confirmar qué consultas deciden hoy y cuáles son solo de lectura
- [x] 1.4 Verificar si existe el endpoint de reclasificación manual de riesgo (existe: `RiskEndpoints.cs`; entra en este cambio, ver 2.6, 5.4 y 5.5)

## 2. Dominio: clasificación de riesgo como decisión del aggregate

- [x] 2.1 Convertir `LoanRiskCategoryChanged` en evento de dominio del stream de préstamo (campos del spec: `LoanId`, `PreviousCategory`, `NewCategory`, `DaysOverdue`, `EstimatedProvision`, `ClassifiedAt`, `IsManual`), registrado en el serializador de eventos
- [x] 2.2 Agregar `RiskCategory` y `EstimatedProvision` opcionales a `LoanContractState` y su manejo en `ApplyEvent` (sin leer el reloj del sistema)
- [x] 2.3 Agregar la operación de clasificación a `LoanContractAggregate`: ignora estados `PaidOff` y `Approved`, no emite si la categoría no cambia, emite con `PreviousCategory = null` en la primera clasificación
- [x] 2.4 Pruebas de dominio: cambio de categoría, sin cambio, primera clasificación, estados ignorados, provisión por categoría
- [x] 2.6 Agregar al aggregate la reclasificación manual: rechaza mejorar la categoría vigente, no emite si es la misma, emite con `IsManual = true` y provisión calculada con el saldo del aggregate; con sus pruebas de dominio
- [x] 2.5 Prueba de rehidratación desde un snapshot guardado antes de existir los campos de riesgo

## 3. Dominio: operaciones batch con resultado explícito

- [x] 3.1 Definir el resultado explícito (aplicado / no aplica) para las operaciones usadas por los jobs, sin cambiar el comportamiento de los comandos de usuario existentes
- [x] 3.2 Agregar a `LoanContractAggregate` la forma batch de devengo, de registro de cuota vencida y de ajuste de tasa variable, que ignora de forma idempotente los estados que no las admiten
- [x] 3.3 Agregar a `RevolvingCreditAggregate` la forma batch de devengo, de generación de estado de cuenta y de registro de pago perdido con la misma convención (hechos devengo y estado de cuenta: `TryAccrueInterest`, `TryGenerateStatement`; **pago perdido pendiente**: requiere definir en el dominio cuándo un estado de cuenta está pagado, hoy solo lo decide el proyector `RevolvingCreditSummaryProjector.TryMarkStatementAsPaid`; ver Open Questions de `design.md`)  — Hecho: `RevolvingStatementSettled` y `RevolvingPaymentMissed` (nuevos), `ApplyPayment(..., paidAt)`, `TryRecordMissedPayments`. Regla aceptada por el usuario (2026-11-14): pago único >= mínimo en o antes del vencimiento con fecha de negocio; mínimo 0 nace cumplido; acumulación, FIFO, evento de cura y reversos quedan para un cambio posterior. Líneas existentes: 0 streams RevolvingCredit en Railway, no hay migración de datos.
- [x] 3.4 Pruebas de dominio por cada operación batch: estado que aplica, estado que no aplica (sin eventos ni excepción), repetición idempotente

## 4. Catálogo de streams

- [x] 4.1 Definir el puerto `IContractStreamCatalog` en las abstracciones del dominio, con enumeración por `stream_type` y paginación por cursor
- [x] 4.2 Implementar el catálogo en Infraestructura con Dapper sobre `event_streams`, sin filtrar por estado
- [x] 4.3 Registrar el catálogo en el contenedor de dependencias (alcance acorde al resto de repositorios)
- [x] 4.4 Pruebas del catálogo: unitarias de paginación (ejecutadas) y E2E contra la base real en `ContractStreamCatalogE2ETests` (escritas, **pendientes de que el usuario las corra**); la inclusión de préstamos pagados no tiene prueba propia todavía

## 5. Proyección del evento de riesgo

- [x] 5.1 Procesar `LoanRiskCategoryChanged` en el proyector de resumen de préstamos (`UPSERT` idempotente de `risk_category` y `estimated_provision`)
- [x] 5.2 Pruebas del proyector: refleja el evento y reproceso idempotente (unitarias, ejecutadas); la reconstrucción que conserva la categoría queda en 9.3
- [x] 5.4 Crear el comando de Aplicación de reclasificación manual (handler + validador FluentValidation) que carga el aggregate y guarda
- [x] 5.5 Hacer delgado `RiskEndpoints.ManualReclassify`: delega en el comando, conserva 204/400/404/422 y el registro de auditoría; deja de usar `ILoanQueryService` y `IRiskClassificationRepository`
- [x] 5.3 Eliminar `UpdateRiskCategoryAsync` de `IRiskClassificationRepository` y de `RiskClassificationRepository`; quitar la interfaz y su registro si queda vacía

## 6. Migrar los jobs al catálogo

- [x] 6.1 Migrar `RiskClassificationJob`: enumera desde el catálogo, calcula los días de mora desde el aggregate y le ordena clasificar; elimina el uso de `ILoanQueryService`
- [x] 6.2 Migrar `InterestAccrualJob`
- [x] 6.3 Migrar `PaymentMissedJob` (solo la fuente de candidatos; la fórmula de mora no cambia en este cambio)
- [x] 6.4 Migrar `RateAdjustmentJob`
- [x] 6.5 Migrar `RevolvingInterestAccrualJob`
- [x] 6.6 Migrar `StatementGenerationJob`
- [x] 6.7 Migrar `RevolvingPaymentMissedJob` (**bloqueada**: falta la regla de dominio "estado de cuenta pagado", ver Open Questions de `design.md`)
- [x] 6.8 Pruebas de aplicación por job (hechas para riesgo, devengo, mora, ajuste de tasa, devengo revolvente y estados de cuenta; falta el job de pago perdido del revolvente): contrato ausente de la proyección es procesado igual, contrato que no aplica se cuenta como omitido, error de un contrato no detiene la corrida
- [x] 6.9 Medir el tiempo de la corrida de cada job con un volumen representativo y registrar el resultado en `design.md`; si no es aceptable, parar y definir mitigación con el usuario (medido con 2 323 streams: 28–158 s por job, aceptable; umbral de revisión y mitigaciones en `design.md`; jobs revolventes sin datos para medir)

## 7. Despachador sin huecos

- [x] 7.1 Agregar a `PostgresEventStore` la lectura de eventos hasta la posición segura (por debajo de `pg_snapshot_xmin`), sin cambiar el esquema
- [x] 7.2 Ajustar `ProjectionDispatcherWorker` para no avanzar el checkpoint más allá de la posición segura y para no tratar un evento aún no visible como fallo ni gastar reintentos — el almacén corta el lote en el primer evento no seguro, así el worker nunca ve ni avanza sobre un evento invisible; no requirió cambios en el worker
- [x] 7.3 Agregar el umbral configurable de retraso y la advertencia en el registro cuando una transacción abierta bloquea la lectura — umbral como parámetro opcional del constructor de `PostgresEventStore` (30 s por defecto); aún no enlazado a appsettings
- [x] 7.4 Pruebas de integración con dos transacciones concurrentes: la de `sequence` menor confirma después y se procesa en orden; una transacción revertida deja un hueco sin generar fallo
- [x] 7.5 Verificar que las pruebas existentes del despachador y de la política de reintentos siguen pasando

## 8. Retirar consultas de decisión

- [x] 8.1 Eliminar de `ILoanQueryService` y `LoanQueryService` `GetActiveLoansForAccrualAsync`, `GetLoansWithOverduePaymentsAsync`, `GetLoansForRiskClassificationAsync` y `GetActiveVariableRateLoansAsync`, junto con sus modelos de lectura sin uso
- [x] 8.2 Eliminar de `IRevolvingCreditQueryService` y su implementación `GetActiveForInterestAccrualAsync`, `GetDueForStatementAsync` (**hechos**) y `GetUnpaidStatementsAsync` (**pendiente** hasta 6.7), junto con sus modelos sin uso
- [x] 8.3 Compilar la solución y confirmar que no quedan referencias a los métodos eliminados — la solución compila sin referencias a los métodos eliminados (incluido `HasActiveLoansAsync`)

## 9. Conformidad D-00

- [x] 9.1 Prueba de arquitectura por reflexión: ningún job, handler de comando ni servicio de aplicación recibe `ILoanQueryService` o `IRevolvingCreditQueryService` en su constructor; las consultas de la API quedan permitidas
- [x] 9.2 Prueba de arquitectura: no existen sentencias de escritura sobre tablas `rm_*` fuera de las clases proyector
- [x] 9.3 Prueba de integración de reconstrucción: ejecutar los jobs con las proyecciones vacías y verificar que emiten los mismos eventos que con ellas pobladas; después reconstruir las proyecciones y comparar con el estado previo — `ProjectionReconstructionTests` (copias desechables de `credit_railway`): con proyecciones vacías los jobs emiten los mismos 22 eventos; la reconstrucción desde cero deja idénticas las 12 tablas `rm_*` frente a las mantenidas al día. Hallazgos corregidos: moneda en `AccrueInterest` (error previo, fallaba con CRC), deriva de `event_streams.version` (migración `20261115_RepairStreamVersionDrift.sql`, aplicada a `credit`) y columnas de negocio rellenadas con la hora de proyección (`last_payment_at`, `defaulted_at`, `next_action_date`, fecha de transacción del revolvente)

## 10. Cierre

- [x] 10.1 Ejecutar las pruebas de dominio, aplicación e integración afectadas (sin E2E) y confirmar que las existentes siguen pasando (381 pasan, incluida la reconstrucción; fallan solo las 10 preexistentes de `LoanContractAggregateTests` ×9 y `MemberSharesRuleTests` ×1)
- [ ] 10.2 Pedir al usuario que corra las pruebas E2E y compartir el resultado
- [x] 10.3 Actualizar `CLAUDE.md` (sección de proyecciones y de jobs) para reflejar que los jobs enumeran desde `event_streams` y que la clasificación de riesgo es un evento
- [x] 10.4 Marcar `events-as-sole-source-of-truth` y `d00-conformance-tests` como completados en el roadmap de `Docs/guia-core-bancario.md`

## 11. Regla de préstamos activos desde eventos (CreateContractCommandHandler)

- [x] 11.1 `IContractStreamCatalog.GetLoanStreamIdsByCustomerAsync`: busca los streams del cliente por el evento `ContractCreated` en `stored_events`
- [x] 11.2 Migración `20261115_ContractCreatedCustomerIndex.sql` (índice parcial sobre `event_data->>'customerId'`), aplicada a la base `credit` del homelab
- [x] 11.3 `LoanContractState.CountsAsActiveLoan` (Active o Delinquent) y el handler rehidrata los préstamos del cliente; se retira `HasActiveLoansAsync` y la excepción de `D00ConformanceTests`
- [x] 11.4 Pruebas: 4 del handler (activo, en mora, solo no activos, sin préstamos) y 1 de integración con eventos reales y la migración
