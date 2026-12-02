# Guía de evolución hacia Core Bancario

**Fecha:** 2026-11-14
**Rama analizada:** `development` (commit `c78e481`)
**Revisión:** Arquitecto de sistemas (.NET / DDD / hexagonal) + experto en banca y finanzas
**Estado:** Documento vivo. Es la guía de trabajo oficial del proyecto.
**Antecedente:** [diagnostico-core-credito-cooperativa.md](diagnostico-core-credito-cooperativa.md) (2026-08-08). Algunos puntos de ese diagnóstico ya se corrigieron, por ejemplo la política de crédito por producto. Este documento lo reemplaza como referencia.

---

## Cómo usar este documento

0. **El principio D-00 (Smart Contract basado en eventos) no es negociable.** Ninguna otra decisión ni propuesta puede contradecirlo.
1. **La sección 3 (Decisiones) es vinculante.** Cualquier propuesta OpenSpec debe ser coherente con ella. Para cambiar una decisión, se edita aquí primero y se registra la fecha.
2. **La sección 8 (Roadmap) es el backlog maestro.** Cada ítem se convierte en un cambio OpenSpec (`/opsx:propose <nombre>`). El nombre sugerido está entre paréntesis. Se marca `[x]` cuando el cambio se archiva.
3. **La sección 9 (Preguntas abiertas) bloquea trabajo.** Un ítem del roadmap que dependa de una pregunta abierta no se propone hasta que esté respondida.
4. **Las referencias a código** son relativas a `Src/Core/` salvo que se indique otra ruta. Pueden desactualizarse a medida que se corrijan los hallazgos.

---

## 1. Resumen ejecutivo

- **Qué es hoy:** un motor de originación y servicio de crédito para cooperativa (préstamo a plazo y crédito revolvente). La base técnica es sólida: event sourcing con hash encadenado, concurrencia optimista, outbox transaccional, `decimal` en todo el dominio, y CRM con flujos de aprobación.
- **Qué no es:** un core bancario. No hay contabilidad general (ni plan de cuentas ni asientos), ni cuentas de depósito o ahorro, ni tarjetas, ni KYC/AML, ni fecha contable o cierre diario, ni autenticación.
- **Defectos en préstamos que afectan dinero real** (ver sección 4):
  - Los préstamos que no son en USD no devengan intereses.
  - Un pago parcial esconde la mora.
  - El default automático nunca se dispara.
  - Los préstamos en mora no pueden pagar por el canal asíncrono.
  - Los excedentes de pago se pierden.
- **Riesgo arquitectónico:** procesos financieros como el devengo y la mora toman decisiones con proyecciones eventualmente consistentes.
- **Madurez estimada:** 25-30% en crédito; 0% en captación, tarjetas y contabilidad.
- **Camino crítico:** corregir préstamos → perfil de jurisdicción + fecha contable + contabilidad general → libro de cuentas y ahorro → tarjetas.

---

## 2. Visión objetivo

Un core de **Smart Contracts financieros basados en eventos** (por ahora sin blockchain; ver D-00), **multi-jurisdicción** y **multi-tipo de entidad** (banco, cooperativa supervisada y entidad financiera no supervisada) que soporte:

- **Captación:** ahorro a la vista, ahorro programado, plazo fijo/CDP/CDT, ahorro navideño o escolar, cuentas de nómina, mancomunadas, de menores, multimoneda y aportaciones o capital social.
- **Colocación:** préstamos a plazo y crédito revolvente (ya existen y hay que llevarlos a nivel regulatorio).
- **Medios de pago:** tarjeta de débito, autorizada primero por un procesador externo (Novopayment o Nuek) y más adelante, opcionalmente, por un autorizador propio.
- **Transversales:** contabilidad general, cliente único (CIF) con KYC/AML, cierre diario, pagos y transferencias, tarifario, seguridad y doble control, reportería regulatoria.

---

## 3. Decisiones de arquitectura y negocio

| ID | Decisión | Estado |
|----|----------|--------|
| **D-00** | **El core es un Smart Contract basado en eventos: los eventos son la única verdad y las proyecciones nunca deciden** | **Principio rector; no negociable** |
| D-01 | La jurisdicción es configurable mediante un perfil regulatorio | Aceptada |
| D-02 | El tipo de entidad se modela como un perfil de capacidades | Aceptada |
| D-03 | La autorización de tarjetas es un puerto; el primer adaptador es un procesador externo | Aceptada; falta elegir proveedor y modelo |
| D-04 | La clasificación contable del capital social depende de la jurisdicción | Aceptada; faltan parámetros por país |
| D-05 | El destino de los excedentes de pago se configura por producto y puede reclasificarse | Aceptada; falta la regla de recálculo |
| D-06 | Las decisiones sobre saldos (por ejemplo la autorización de tarjetas) se toman en el aggregate reconstruido desde sus eventos; el rendimiento se resuelve con snapshots, no con tablas de saldo | Aceptada (revisada 2026-11-14 por D-00) |
| D-07 | La contabilidad es un contexto event-sourced que deriva sus asientos de forma determinista de los eventos de negocio, con entrega exactamente una vez | Aceptada |
| D-08 | La fecha contable y la fecha valor son conceptos del dominio; no se usa `DateTime.UtcNow` en el dominio | Aceptada |
| D-09 | Se reestructura la solución en bounded contexts explícitos | Aceptada; requiere su propia propuesta |

### D-00. Smart Contract basado en eventos (principio rector)

**Contexto:** la identidad del producto es que el core sea un **Smart Contract**, por ahora sin blockchain. Cada préstamo, línea, cuenta, plazo fijo, aportación o tarjeta es un **contrato que se ejecuta solo**, y su verdad son únicamente sus eventos. Ninguna decisión de esta guía puede contradecir este principio.

**Reglas:**

1. **Los eventos son la única fuente de verdad.** El estado de un contrato es `fold(ApplyEvent, eventos del stream)`. No existe ninguna columna de saldo, estado o mora que sea "la verdad".
2. **Solo el aggregate decide.** Toda decisión con efecto económico (aprobar, devengar, aplicar un pago, declarar mora, autorizar una tarjeta, rescatar aportaciones) la toma el aggregate **reconstruido desde su stream** (snapshot + eventos posteriores). Ninguna proyección, read model ni tabla auxiliar participa en una decisión.
3. **Las proyecciones solo sirven para leer.** Sirven para consultas, listados, reportes y pantallas. Se pueden borrar y reconstruir en cualquier momento sin perder nada. Pueden ser asíncronas o síncronas (en la misma transacción), pero **ninguna** es fuente de verdad.
4. **Las proyecciones pueden sugerir, pero solo el aggregate decide.** Si un proceso batch usa una proyección para elegir candidatos, la lista debe ser un superconjunto (sin falsos negativos), y el aggregate valida y decide. La fuente canónica para enumerar contratos es `event_streams` (por `stream_type`), que es parte del event store.
5. **Los términos del contrato quedan fijos en el contrato.** El evento de creación (`ContractCreated`, `AccountOpened`, `SharesSubscribed`…) **copia** los términos vigentes: tasa, convención de días, política de excedentes, orden de aplicación de pagos, tarifario y versión de producto y jurisdicción. Así, cambiar un producto o un parámetro de jurisdicción **no** altera los contratos ya firmados. Los términos solo cambian mediante eventos de enmienda explícitos (`ContractRestructured`, `RateAdjusted` por cláusula de tasa variable, `ExcessReclassificationApproved`…).
6. **Determinismo.** Con los mismos eventos se obtiene siempre el mismo estado. `ApplyEvent` es una función pura: el reloj, las tasas de referencia, el tipo de cambio y el usuario entran como **datos del evento**, nunca se leen al reproducir (D-08).
7. **Las cláusulas se ejecutan solas.** Cuando una cláusula depende del tiempo (devengo, vencimiento de cuota, mora, capitalización, renovación de un plazo fijo), el cierre diario envía un comando con la fecha contable y el aggregate decide qué aplica según sus términos. Los comandos son idempotentes por (contrato, fecha contable, cláusula).
8. **Integridad verificable.** El hash encadenado por stream (`previous_hash`) ya existe y se conserva. Más adelante se podrá **anclar** periódicamente un hash raíz (por ejemplo un Merkle root diario) en un medio externo o en una blockchain sin cambiar el modelo. La blockchain es una opción futura de publicación, no un requisito.

**Qué implica para el resto de la guía:**
- **D-06:** no hay tablas de saldo que decidan.
- **D-07:** la contabilidad también es event-sourced.
- **C8 y C13:** dejan de ser mejoras deseables y pasan a ser **violaciones del principio** que hay que corregir en la Fase 0. Hoy los procesos batch deciden con `rm_loan_summaries`, y la clasificación de riesgo hace `UPDATE` sobre un read model sin evento.

**Prueba de conformidad que debe tener cada contexto (test de arquitectura):** borrar todas las proyecciones `rm_*`, reconstruirlas desde los eventos y verificar que (a) los read models quedan iguales y (b) ningún comando cambió su resultado mientras las proyecciones estaban vacías.

### D-01. Jurisdicción configurable

**Pregunta del negocio:** ¿puede esto ser configurable para cualquier país y regulador?

**Respuesta:** sí, pero no todo se resuelve con parámetros. Hay tres niveles, y confundirlos es el error más común en cores multipaís.

| Nivel | Qué es | Ejemplos | Cómo se implementa |
|-------|--------|----------|--------------------|
| **1. Parámetros** | Datos que cambian por país sin escribir código | Monedas y decimales (ISO 4217), convención de días, tasas de retención de impuestos, IVA sobre comisiones, umbrales AML, feriados, días de gracia, topes de tasa (usura), días para inactividad, zona horaria y hora de corte del día contable | Tablas versionadas con fecha de vigencia, agrupadas en un `JurisdictionProfile` |
| **2. Estrategias** | Reglas con lógica propia por regulador; se elige la implementación por configuración, pero cada una se programa | Método de clasificación de riesgo y provisiones (SUGEF, CNBV, Supersolidaria, NIIF 9), cálculo de impuestos, reportes regulatorios, plan de cuentas oficial, rieles de pago (SINPE, SPEI, ACH), validación de documentos de identidad | Una interfaz de dominio (`IRiskClassificationStrategy`, `ITaxWithholdingStrategy`, `IRegulatoryReport`, `IPaymentRailAdapter`) con una implementación por jurisdicción, registrada por clave |
| **3. Invariantes** | Lo que nunca es configurable | Partida doble (débitos = créditos), moneda obligatoria en `Money`, eventos inmutables, fecha valor en cada movimiento, auditoría | Código de dominio |

**Implicaciones:**
- `UnderwritingPolicy`, `CreditProduct` y los futuros productos de ahorro referencian un `JurisdictionProfile` en lugar de llevar valores fijos (hoy, por ejemplo, `RiskCategoryTable` y las listas de monedas en los validadores tienen valores fijos en código).
- Agregar un país implica cargar parámetros e implementar las estrategias que falten para ese regulador. Esto es un **paquete de localización**, no solo configuración. Conviene comunicarlo así a clientes y comerciales.
- Ver la pregunta abierta Q-01 sobre si el despliegue es multi-tenant.

### D-02. Tipo de entidad como perfil de capacidades

El sistema debe servir a bancos, cooperativas supervisadas y entidades no supervisadas. En lugar de condicionales por tipo de entidad en el código, se define un **perfil de capacidades** por entidad:

```
EntityCapabilities
  CanTakeDemandDeposits      // a la vista; normalmente solo bancos y cooperativas supervisadas
  CanTakeTermDeposits
  CanIssueDebitCards
  HasMemberShares            // cooperativas: aportaciones y capital social
  RequiresReserveRequirement // encaje legal
  RequiresBaselCapital
  RegulatoryReportingSet     // qué reportes aplican
```

Los comandos de dominio que dependan de una capacidad la validan, por ejemplo `OpenDepositAccount` exige `CanTakeDemandDeposits`. Esto evita que una entidad no supervisada capte del público por error de configuración.

### D-03. Autorización de tarjetas como puerto

**Contexto:** en esta etapa autoriza un procesador externo (Novopayment o Nuek). En el futuro se podría autorizar con un autorizador propio.

**Decisión:**
- El contexto *Card Authorization* define un puerto de entrada (solicitud de autorización, reverso, notificación de clearing) y un puerto de salida (gestión de tarjetas: emisión, bloqueo, límites, PIN).
- Cada procesador es un **adaptador** con su capa de traducción (ACL). El autorizador propio sería otro adaptador, sobre ISO 8583, sin tocar el dominio.
- El PAN, el PIN y el CVV **nunca** entran al core. Se trabaja con el token o la referencia del procesador. Eso reduce el alcance PCI-DSS del core.

**Hay que confirmar con cada proveedor cuál de estos dos modelos soporta** (pregunta Q-03). La diferencia cambia el diseño:

| Modelo | Cómo funciona | Qué exige al core |
|--------|---------------|-------------------|
| **A. Autorización en línea contra el core** | El procesador consulta al core en cada transacción, con un tiempo de respuesta acotado | Saldo disponible con lectura fuerte y baja latencia (D-06), alta disponibilidad, respuesta por defecto (*stand-in*) si el core no responde |
| **B. Saldo espejo en el procesador** | El procesador mantiene su propio saldo autorizable y el core lo fondea o sincroniza | Sincronización de saldo, conciliación diaria entre los dos saldos y manejo de diferencias. El saldo del core y el autorizable pueden diferir |

El dominio del core se diseña para soportar ambos: los montos retenidos (`PlaceHold`, `CaptureHold`, `ReleaseHold`) existen en los dos modelos; en el B se generan a partir de las notificaciones del procesador.

### D-04. Capital social (aportaciones)

Ver la sección 5 para el análisis completo.

**Decisión:** las aportaciones se modelan como un producto propio (`MemberShareAccount`), separado de los depósitos. Su **clasificación contable** (patrimonio, pasivo o mixta) y sus **reglas de rescate** son parámetros del `JurisdictionProfile` y de los estatutos de cada entidad, no del código.

### D-05. Excedentes de pago configurables y reclasificables

**Contexto:** el negocio ya usó un modelo en Multimoney. El excedente se aplicaba por defecto a capital, y el cliente podía llamar para que se transformara en adelanto de cuotas.

**Decisión: el producto define una política de excedentes:**

```
ExcessPaymentPolicy (por CreditProduct, versionada)
  DefaultAllocation:
    ApplyToPrincipalReduceTerm         // abono a capital, misma cuota, menos plazo
    ApplyToPrincipalReduceInstallment  // abono a capital, mismo plazo, cuota menor
    AdvanceInstallments                // se pagan las cuotas siguientes por adelantado
    HoldAsCreditBalance                // saldo a favor; se aplica en la próxima cuota
    Refund                             // devolución al cliente / cuenta
  AllowReclassification: bool
  ReclassificationTargets: [...]       // a qué destinos se permite cambiar
  ReclassificationWindowDays: int      // cuánto tiempo después del pago
  ReclassificationRequiresApproval: bool  // doble control
  PrepaymentPenalty: ...               // si aplica por ley/contrato
```

**Flujo de reclasificación (event sourced):**

```
PaymentReceived (excedente X, fecha valor F)
  → ExcessAllocated (destino = DefaultAllocation)
  ... el cliente llama ...
  → ExcessReclassificationRequested (nuevo destino, solicitado por, canal)
  → [doble control si aplica] ExcessReclassificationApproved
  → ExcessAllocationReversed (asiento contable de reverso)
  → ExcessAllocated (nuevo destino, misma fecha valor F)
  → InterestRecalculated (diferencia de intereses desde F)
```

**Problema financiero que hay que resolver (pregunta Q-05):** si el excedente se aplicó a capital en la fecha F, desde F se devengó menos interés. Al convertirlo en adelanto de cuotas, el capital vuelve a ser mayor desde F. La diferencia de interés se puede tratar de dos maneras:
- **Retroactiva:** se recalcula el devengo desde la fecha valor F y se registra un ajuste. Es lo correcto financieramente, pero exige un motor de recálculo con fecha valor pasada.
- **Prospectiva:** la reclasificación solo cambia el futuro y la diferencia se absorbe. Es más simple, pero genera una diferencia que hay que documentar y que puede objetarse.

**Prerrequisito:** para poder adelantar cuotas, el préstamo debe llevar el estado de cada cuota (hallazgo C2).

### D-06. Decisiones sobre saldos desde el aggregate (revisada por D-00)

> **Revisión 2026-11-14:** la versión inicial proponía una tabla `account_balances` síncrona como saldo de consulta fuerte. Se descarta porque, en la práctica, se convertiría en una segunda fuente de verdad, en contra de D-00.

Una cuenta con tarjeta de débito necesita decidir rápido y con consistencia fuerte, por ejemplo "¿hay saldo disponible para retener 50.000?". Se resuelve así, sin salir del modelo de eventos:

- **El aggregate `DepositAccount` decide.** `PlaceHold` valida el saldo disponible sobre el estado reconstruido y emite `HoldPlaced` o lo rechaza. La concurrencia la serializa la versión esperada del stream (concurrencia optimista que ya existe). No hay bloqueos sobre tablas de saldo.
- **El rendimiento se resuelve con snapshots,** que son estado derivado y verificable, se pueden recalcular desde los eventos y se validan con la versión del stream:
  - Política de snapshot por tipo de stream. Para cuentas de alta frecuencia, por ejemplo, cada 20-50 eventos y siempre al cierre diario. Hoy es cada 50 fijo (`LoanContractRepository.cs:15`).
  - La carga típica es un snapshot más pocos eventos, del orden de milisegundos en Postgres.
- **Ruta de escala futura** (sin necesidad de un framework nuevo hoy): si la latencia de autorización no alcanza, se mantiene el aggregate **en memoria** por cuenta, en un proceso dueño de ese stream, reconstruido desde eventos y actualizado al persistir cada evento. Sigue siendo estado derivado de los eventos; solo cambia dónde vive. Cualquier tecnología para esto requiere justificación y una propuesta explícita.
- **Saldo para pantallas y APIs de consulta:** una proyección `rm_account_balances` (asíncrona o síncrona) solo para mostrar. Nunca se usa para autorizar.
- **Procesos batch financieros** (devengo, mora, capitalización): enumeran contratos desde `event_streams` por `stream_type` y envían el comando a cada aggregate, que decide (D-00, regla 4).
- **Con el procesador de tarjetas en modelo B (saldo espejo, D-03),** el saldo del procesador es un sistema externo que se **concilia** contra los eventos del core. Si difieren, gana el core.

### D-07. Contabilidad downstream con entrega exactamente una vez

- Los aggregates emiten eventos de negocio y **no** conocen cuentas contables.
- Un mapeador de eventos a asientos, configurado con plantillas contables por producto, evento y jurisdicción, genera los asientos.
- **La contabilidad también es event-sourced (D-00).** Cada asiento es un evento `JournalEntryPosted` del aggregate `JournalBatch`, con referencia al `event_id` de negocio que lo originó. Los saldos contables son proyecciones de esos eventos. Con los mismos eventos de negocio y la misma versión de plantilla se obtienen los mismos asientos; por eso la versión de plantilla viaja en el evento contable.
- El consumo debe ser **exactamente una vez por `event_id`**, no puede saltarse huecos de `sequence` y no puede avanzar si falla. Es lo opuesto al comportamiento actual del `ProjectionDispatcherWorker`, que es aceptable para read models pero no para contabilidad.
- Cada día se cuadran los auxiliares (saldos de préstamos, cuentas y tarjetas) contra el mayor.

### D-08. Tiempo como concepto de dominio

- Todo comando financiero recibe `BusinessDate` (fecha contable) y `ValueDate` (fecha valor). Los eventos los transportan.
- `ApplyEvent` nunca lee el reloj del sistema, para que la reproducción de eventos sea determinista.
- La fecha contable avanza solo en el cierre diario, con la zona horaria y la hora de corte de la jurisdicción.

### D-09. Bounded contexts explícitos

Hoy todo cuelga de `CreditSystem.*`. La estructura objetivo es la de la sección 7. Por ser un cambio arquitectónico, requiere su propia propuesta OpenSpec antes de crear el primer contexto nuevo (Ledger o Deposits).

### D-10. Ciclo de vida de la cartera de crédito

Definido por el negocio el 2026-12-01. Es la clasificación de cada operación; se deriva de eventos y vive en el aggregate (D-00), no en una columna escrita por un job.

| Etapa | Cómo se llega | Criterio |
|-------|---------------|----------|
| 1. Vigente | Automática | No tiene obligaciones vencidas |
| 2. Vencida | Automática | Tiene cuotas pendientes después de su vencimiento |
| 3. En mora | Automática | Superó los días de gracia establecidos |
| 4. Cobro administrativo | Por reglas o asignación | Se cumplen criterios de gestión de cobro |
| 5. Cobro judicial | Por evento o proceso | Existe una gestión judicial formal |
| 6. Castigada | Por política y aprobación | Cumple criterios contables y de riesgo; es un reconocimiento contable de pérdida y la obligación del deudor no desaparece necesariamente |

Decisiones:
- **Umbrales configurables por política** (como `GracePeriodDays`), con valores por jurisdicción (D-01). Ningún día fijo en el código.
- **Intereses en suspenso desde cobro administrativo:** al entrar a la etapa 4 se suspende el devengo del interés corriente. Resuelve C11 para este alcance.
- **Pagos:** se aceptan siempre, también en cobro judicial y en cartera castigada. En castigada se registran como **recuperación** con evento propio para la contabilidad.
- **Efectos confirmados como necesarios:** trasladar el crédito a cobro administrativo o judicial, suspender el devengo corriente y excluirlo del reporte de cartera activa.
- `Default` (90 días) deja de ser una etapa del negocio; se sustituye por las etapas anteriores. Qué hacer con el estado y con los eventos históricos `ContractDefaulted` se decide en la propuesta OpenSpec.

Reglas por etapa (respondidas el 2026-12-01):
- **Cobro administrativo:** el crédito queda elegible al llegar a N días en mora (umbral por política) y un gestor lo asigna con un comando que registra quién, cuándo y a quién; también puede asignarse antes del umbral. Como hoy no existe el contexto de Cobranza, **se creará en su momento un evento de dominio de Cobranza** que dispare la transición; hasta entonces la etapa 4 queda sin implementar.
- **Cobro judicial:** lo dispara un evento del proceso judicial formal. Datos obligatorios: número de expediente, despacho o juzgado, fecha de presentación y abogado o gestor responsable.
- **Castigada:** doble control. Un usuario solicita el castigo y otro, con rol distinto, lo aprueba; ambos quedan en los eventos. Depende de roles (C17) y de Q-11.
- **Reversión:** de mora se vuelve solo a vigente al cubrir todo lo vencido. Cobro administrativo y judicial requieren un cierre explícito de la gestión (un evento con responsable); el pago no los saca solo. Una cartera castigada no vuelve a vigente.

Valores iniciales de umbrales (días de atraso de la cuota vencida más antigua; dados por el negocio el 2026-12-01, para el homelab y como punto de partida; cada jurisdicción los sobrescribe por política):

| Etapa | Días |
|-------|------|
| En mora | 30 |
| Elegible para cobro administrativo | 60 |
| Cobro judicial | 90 |
| Castigo (elegible para solicitar) | 180 |

Por definir: cómo se relacionan estos valores con los 5 días de gracia actuales (cargo fijo e interés moratorio), y si cobro judicial y castigo se vuelven elegibles al llegar a esos días o solo con el evento o la aprobación.

Pendiente de definir (ver Q-14): valores por jurisdicción distintos de los iniciales, qué ocurre con el interés moratorio y los cargos mientras el interés corriente está en suspenso, y la relación con provisiones (C13) y con el reporte de cartera.

---

## 4. Diagnóstico del código actual

### 4.1 Lo que ya está bien

| Capacidad | Evidencia | Valor bancario |
|---|---|---|
| Event store con concurrencia optimista, hash encadenado y outbox en la misma transacción | `CreditSystem.Infrastructure/EventStore/PostgresEventStore.cs:84-152`, `:407-412`, `:341` | Evidencia de no manipulación del historial y publicación al menos una vez. Base para el libro de cuentas |
| `decimal` en el dominio; `Money` valida la moneda | `CreditSystem.Domain/ValueObjects/Money.cs` | Sin errores de punto flotante |
| Orden de aplicación de pagos configurable | `ValueObjects/PaymentWaterfall.cs`, migración `20260810_AddSocialCapitalAndWaterfall.sql` | La prelación suele ser regulatoria |
| Cinco métodos de amortización | `Services/Amortization/*` | Cubre el portafolio típico |
| Tasa variable (referencia + spread) | `ValueObjects/InterestRate.cs:33-43`, `RateAdjustmentJob` | Base para préstamos indexados |
| Desembolso en tres pasos | `LoanContractAggregate.cs:79-115` | Separa la instrucción de la confirmación |
| Motor de reglas y política de crédito por producto | `Rules/ContractEngine.cs`, `Models/UnderwritingPolicy.cs` | Riesgo parametrizable |
| Garantías tipificadas | `Enums/GuaranteeType.cs`, `Entities/LoanGuarantee.cs` | Mitigación de provisiones, relación préstamo/garantía |
| Socio de cooperativa y capital social | `Aggregates/CooperativeMember/*` | Semilla de `MemberShareAccount` |
| Bloqueos para procesos batch | `Infrastructure/Locking/PostgresAdvisoryLock.cs` | Sin devengos dobles |
| CRM con flujos de aprobación | `Src/Crm/Crm.Domain/*` | Patrón reutilizable para doble control |

### 4.2 Hallazgos en préstamos y crédito revolvente

#### Críticos

| ID | Hallazgo | Evidencia | Recomendación |
|----|----------|-----------|---------------|
| C1 | **Los préstamos que no son en USD no devengan intereses.** `new Money(interest.Amount * days)` no pasa la moneda, así que toma USD por defecto. Al sumarlo a un saldo en CRC lanza una excepción, y el job solo deja un warning | `LoanContractAggregate.cs:123`, `Money.cs:19`, `Job/InterestAccrualJob.cs:78-84` | Pasar `State.Principal.Currency`. Quitar el valor por defecto `"USD"` de `Money` (moneda obligatoria) |
| C2 | **Un pago parcial cuenta como cuota pagada.** Cualquier pago suma 1 a `PaymentsMade` y adelanta `NextPaymentDue`, lo que esconde la mora | `LoanContractAggregate.cs:407-410` | Estado por cuota (pendiente, parcial, pagada, vencida). Mora desde la cuota impaga más antigua |
| C3 | **El default automático nunca se dispara.** La mora se registra al vencer la gracia (los días de atraso nunca llegan a 90) y las corridas siguientes fallan con "already processed" | `LoanQueryService.cs:264`, `LoanContractAggregate.cs:206,228` | Proceso diario de antigüedad de mora, independiente del registro de cuota vencida |
| C4 | **Préstamos en mora y líneas congeladas no pueden pagar** por el canal asíncrono | `ProcessPaymentConsumer.cs:75`, `ProcessRevolvingPaymentConsumer.cs:71` | Aceptar `Delinquent`, `Default` y `Frozen` |
| C5 | **Los excedentes de pago se pierden** | `PaymentWaterfall.cs:41-91`, `RevolvingCreditAggregate.cs:140-147` | Implementar D-05 |
| C6 | **La cancelación anticipada omite el interés moratorio** y falla porque el principal no llega a cero | `GetPayoffAmountQueryHandler.cs:40`, `PayoffContractCommandHandler.cs:91` | Operación de dominio `Payoff(asOf)` que devenga hasta la fecha y aplica de forma atómica |
| C7 | **La reproducción de eventos no es determinista**: `DateTime.UtcNow` y `Money.Zero()` sin moneda dentro de `ApplyEvent` | `LoanContractAggregate.cs:408,429,449-451` | Implementar D-08 |
| C8 | **Las decisiones financieras se toman con proyecciones.** El despachador puede saltarse eventos (huecos de `sequence` con transacciones concurrentes) y avanza el checkpoint aunque haya fallado | `LoanQueryService.cs:240-290,386-400`, `ProjectionDispatcherWorker.cs:182` | **Viola D-00.** Los procesos batch enumeran desde `event_streams` y el aggregate decide. Manejar los huecos de secuencia en el despachador |

#### Altos

| ID | Hallazgo | Evidencia | Recomendación |
|----|----------|-----------|---------------|
| C9 | El calendario usa base 30/360 y el devengo actual/365; nunca cuadran | `InterestRate.cs:45-46` | `DayCountConvention` por producto, usada en calendario y devengo |
| C10 | El interés diario se redondea antes de acumular; la escala está fija en 2 decimales | `InterestRate.cs:51-52`, `Money.cs:24` | Acumulador de alta precisión. Escala y modo de redondeo por moneda |
| C11 | No hay devengo en mora ni suspensión de devengo regulatoria | `LoanContractAggregate.cs:119` | Estado de suspensión de devengo y registro en cuentas de orden; umbral por jurisdicción |
| C12 | El interés moratorio se calcula sobre el saldo total y no sobre el capital vencido | `Job/PaymentMissedJob.cs:91-98,137` | Devengo moratorio diario sobre el capital vencido, con topes legales |
| C13 | **Viola D-00.** La clasificación de riesgo hace `UPDATE` directo al read model, sin evento. La provisión no resta garantías. La tabla de categorías está fija en código | `RiskClassificationRepository.cs:18-23`, `RiskClassificationService.cs:10`, `RiskCategoryTable.cs` | Contexto Credit Risk con eventos y estrategia por jurisdicción (D-01) |
| C14 | La reestructura usa siempre método francés, "cura" la mora de inmediato y no contabiliza la condonación | `LoanContractAggregate.cs:259-280,433-444` | Marca de reestructurado, periodo de cura, eventos `DebtForgiven` e `InterestCapitalized` |
| C15 | No hay castigo (write-off) ni recuperación. Tampoco existe hoy la clasificación de cartera (vigente, vencida, mora, cobro administrativo, cobro judicial, castigada, ver Q-14); `Default` es solo una marca de estado | — | Clasificación de cartera como estado del aggregate, con estados `InAdministrativeCollection`, `InLegalCollection` y `ChargedOff`; efectos de cada etapa (ver Q-14) |
| C16 | Pagos sin deduplicación real; el `PaymentId` es nuevo en cada intento | `ApplyPaymentCommandHandler.cs:47`, `LoanContractEndpoints.cs:317-366` | Referencia externa e idempotencia guardadas en el evento, con índice único transaccional |
| C17 | **No hay autenticación ni autorización.** El usuario de auditoría viene de la cabecera `X-User-Id`, que se puede falsificar | `Program.cs`, `LoanContractEndpoints.cs:370` | OIDC/JWT + roles + doble control |
| C18 | Las monedas aceptadas son inconsistentes entre validadores, y la mora tiene `'USD'` fijo | `CreateContractCommandValidator.cs:7`, `SubmitPaymentCommandValidator.cs:10`, `LoanQueryService.cs:267` | Monedas desde el `JurisdictionProfile` / producto |

#### Medios

| ID | Hallazgo |
|----|----------|
| C19 | El calendario arranca en la creación y no en el desembolso. No hay fecha contable, calendario de feriados ni regla de día hábil |
| C20 | La comisión de apertura no tiene tasa de interés efectiva (NIIF 9) y no se informa al cliente el costo total del crédito |
| C21 | El seguro reutiliza el saldo de `TotalFees`; no hay seguros de desgravamen ni de incendio como cargo periódico |
| C22 | El estado de cuenta del revolvente está incompleto: compras y pagos en 0, interés sobre saldo actual y no promedio, sin periodo libre de intereses |
| C23 | Al cancelar el préstamo se ponen en cero los residuos sin evento contable; `TotalFeesPaid` es incorrecto |
| C24 | El esquema base (`stored_events`, `event_streams`, `rm_loan_summaries`) no está versionado. Los tipos `NUMERIC` son inconsistentes entre tablas |
| C25 | El CRM no tiene CIF único (el índice de identificación no es único en `Customer`) ni datos de KYC/AML |

#### Bajos

- `Money` no admite negativos. Está bien para importes, pero el libro contable necesita un tipo con signo.
- El sistema francés está implementado dos veces (`PaymentSchedule.Calculate` y `FrenchAmortizationCalculator`).
- Hay `Math.Pow` en `double` dentro de cálculos financieros.

---

## 5. Capital social / aportaciones: análisis

> Esta sección es una guía de investigación, no asesoría contable ni legal. Los puntos marcados con ⚠️ deben validarse con un contador y un abogado de cada jurisdicción antes de configurarse.

### 5.1 Qué son y qué no son

- Las **aportaciones** (capital social, certificados de aportación) son el aporte del asociado a la cooperativa. Le dan la condición de socio y el derecho a participar en los excedentes.
- **No son depósitos.** No pagan interés contractual (pueden recibir excedentes si la asamblea lo decide), no se retiran libremente, normalmente **no están cubiertas por el seguro de depósitos** y no se mueven con tarjeta.
- Suelen tener una **aportación mínima obligatoria**, que puede ser inicial o periódica (descuento por planilla o un porcentaje del préstamo; el código actual ya tiene `SocialCapitalConfig`).
- Su rescate suele estar **restringido:** solo al retirarse de la cooperativa; no si el socio tiene deudas (o se compensan); con plazos de devolución; con topes anuales de rescate como porcentaje del capital total; y respetando un capital mínimo irreducible.
- Pueden **servir de garantía** de préstamos (pignoración) y compensarse contra deudas en mora al retirarse el socio.

### 5.2 El problema contable: ¿patrimonio o pasivo?

Bajo NIIF, la referencia es **NIC 32** junto con la interpretación **CINIIF 2** (*Aportaciones de socios de entidades cooperativas e instrumentos similares*):
- Las aportaciones son **patrimonio** solo si la entidad tiene el **derecho incondicional de rechazar su rescate**, o si la ley o los estatutos **prohíben** el rescate.
- Si el socio puede exigir la devolución, son **pasivo financiero**.
- Si la prohibición es parcial, por ejemplo un capital mínimo irreducible, la parte prohibida es patrimonio y el resto es pasivo.

En la práctica cada regulador aplica su propia norma contable, que puede apartarse de la NIIF pura ⚠️:

| Jurisdicción | Figura / regulador | Tratamiento a verificar ⚠️ |
|---|---|---|
| Costa Rica | Cooperativas de ahorro y crédito supervisadas por SUGEF, Ley de Asociaciones Cooperativas, marco contable CONASSIF | Confirmar cómo exige el CONASSIF presentar las aportaciones (patrimonio o pasivo) y las reglas de devolución estatutarias |
| México | SOCAP, regulación CNBV (LRASCAP), certificados de aportación (ordinarios, excedentes, voluntarios) | Confirmar el tratamiento de cada tipo de certificado; puede diferir entre ellos |
| Colombia | Cooperativas con actividad financiera, Supersolidaria, aportes sociales con "aportes mínimos no reducibles" | Ejemplo típico de tratamiento **mixto**: el mínimo irreducible es patrimonio y el excedente puede ser pasivo según la norma local |

### 5.3 Consecuencia para el diseño

Como el tratamiento cambia por país e incluso por tipo de aportación, se adopta la decisión D-04:

```
Membership / Member Shares BC
  Aggregate MemberShareAccount (stream por socio y tipo de aportación)
    Subscribe(shareType, committedAmount)
    Contribute(amount, source)            // efectivo, planilla, % de desembolso
    PledgeAsCollateral(loanId, amount) / ReleasePledge
    CreditSurplusDistribution(amount, mode)  // capitalizado o pagado
    RequestRedemption(amount) → ApproveRedemption / RejectRedemption
    OffsetAgainstDebt(loanId, amount)     // al retiro o por mora, si la ley lo permite
    Close (al retiro del socio)
  Events: SharesSubscribed, SharesContributed, SharesPledged, SurplusCredited,
          RedemptionRequested/Approved/Rejected, SharesOffset, ShareAccountClosed

Parámetros (JurisdictionProfile + estatutos de la entidad)
  ShareType: { Ordinary, Voluntary, Excess, ... }
  AccountingClassification: Equity | Liability | Split(irreducibleMinimum)
  RedemptionRules: soloAlRetiro, bloqueadoConDeuda, plazoDevoluciónDías,
                   topeAnualPctCapital, requiereAprobaciónConsejo
  SurplusDistribution: proporcionalAAportaciones | proporcionalAOperaciones | mixto
```

- La plantilla contable (D-07) usa `AccountingClassification` para decidir si un `SharesContributed` va a una cuenta de patrimonio o de pasivo, o se reparte entre ambas.
- El capital social que hoy vive en `CooperativeMember` y en `PaymentApplied.SocialCapitalContributed` migra a este aggregate. El préstamo solo emite el aporte y la cuenta de aportaciones lo registra.

### 5.4 Preguntas que debe responder el negocio

Ver Q-04 en la sección 9.

---

## 6. Brechas por dominio

### 6.1 Contabilidad general (bloqueante n.º 1)

- **Falta:** plan de cuentas configurable por jurisdicción, asientos de doble partida por evento, saldos por cuenta, oficina y moneda, cuentas de orden y transitorias, cuadre de auxiliares contra el mayor, cierres mensual y anual, revaluación cambiaria y reversos.
- **Modelo:**
  - Aggregate `JournalBatch` (por fecha contable y oficina), con la invariante de que débitos y créditos cuadren por moneda.
  - Eventos `JournalEntryPosted`, `JournalEntryReversed`, `AccountingPeriodClosed`.
  - Mapeador `EventToJournalMapper` basado en plantillas contables (D-07).

### 6.2 Libro de cuentas y ahorro

**Tipos de cuenta:** ahorro a la vista, ahorro programado, plazo fijo/CDP/CDT, ahorro navideño o escolar, nómina, cuenta corriente (si la capacidad lo permite), mancomunadas (conjuntas o indistintas), menores con tutor, multimoneda.

**Capacidades mínimas:**
- Saldo contable, disponible y retenido; sobregiro.
- Movimientos con fecha valor y fecha contable.
- Devengo diario por tramos y capitalización (diaria, mensual o al vencimiento).
- Retención de impuestos (estrategia por jurisdicción).
- Bloqueos, embargos y pignoración.
- Inactividad y fondos no reclamados.
- Titulares y reglas de firma.
- Plazo fijo con renovación, cancelación anticipada con penalización y pago periódico de intereses.
- Ahorro programado con cuota, débito automático, meta y penalización por retiro anticipado.

**Modelo:**
```
Deposits BC
  Aggregate DepositAccount: Open, Deposit, Withdraw, PlaceHold, ReleaseHold, CaptureHold,
     AccrueInterest, CapitalizeInterest, WithholdTax, Freeze/Unfreeze, Garnish,
     MarkDormant, Reactivate, Close
  Aggregate TermDeposit: Open, AccrueInterest, PayInterest, Mature, Renew, BreakEarly
  Aggregate AccountMandate: titulares, firmantes, tutor
  Value objects: Balance{Ledger, Available, Held}, ValueDate, TieredRate, OverdraftLimit
```

**Advertencia:** las cuentas de alta frecuencia necesitan una política de snapshots por tipo de stream (hoy es cada 50 fijo, `LoanContractRepository.cs:15`). Todas las decisiones de saldo se toman en el aggregate (D-00, D-06).

### 6.3 Tarjetas de débito

- **Ciclo de vida:** solicitud → emisión (token o referencia del procesador) → física o virtual → activación → bloqueo temporal o definitivo → reemisión o renovación → cancelación.
- **Vinculación** tarjeta–cuenta, principal y secundarias.
- **Límites** por canal (cajero, POS, e-commerce, internacional, sin contacto), diarios y mensuales, en monto y en número de operaciones.
- **Autorización** (D-03): retención del monto, expiración, autorización incremental, reverso.
- **Clearing y settlement:** conciliación entre autorización y presentación, liquidación con el procesador, comisión de intercambio.
- **Disputas:** contracargos con abono provisional al cliente.
- **PCI-DSS:** el core no guarda PAN, PIN ni CVV.

**Modelo:**
```
Card Management BC      Aggregate Card: Issue, Activate, Block, Unblock, Replace, Renew, Cancel, SetLimits
Card Authorization BC   Aggregate Authorization: Approve→PlaceHold, Reverse→ReleaseHold, Expire
Clearing & Disputes BC  Aggregate PresentmentRecord: Match→CaptureHold | Exception
                        Aggregate Dispute: Open, ProvisionalCredit, Chargeback, Represent, Resolve
ACL                     NovopaymentAdapter, NuekAdapter, (futuro) Iso8583Adapter
```

### 6.4 CIF, KYC y AML

- **CIF único:** identificación única por tipo y país; persona física o jurídica; relaciones entre clientes (beneficiario final, representante legal, grupo económico).
- **KYC:** debida diligencia, perfil transaccional esperado, origen de fondos, matriz de riesgo y actualización periódica.
- **Listas:** sanciones y PEP.
- **Monitoreo AML:** alertas, casos, reportes de operaciones sospechosas y reportes de efectivo (umbrales por jurisdicción).
- **Modelo:**
  - Contexto Party upstream, con el CRM como origen: aggregate `Party` con `PartyCreated`, `KycReviewed`, `RiskRatingChanged`, `SanctionsHit`.
  - Contexto AML downstream de todos los movimientos.

### 6.5 Cierre diario y fecha contable

- **Modelo:** aggregates `BusinessDay` y `EodRun` con pasos ordenados y checkpoint por paso.
- **Orden de pasos:** corte → devengo (crédito y ahorro) → mora y antigüedad → capitalización → vencimientos de plazo fijo → débitos automáticos → clasificación y provisión → contabilidad → cuadre → reportes → avanzar fecha.
- **Reemplaza** a los workers actuales independientes basados en `UtcNow`.

### 6.6 Pagos y transferencias

- Transferencias internas, débito automático de cuotas, desembolso a cuenta, órdenes permanentes, acreditación de planillas y rieles externos (estrategia por jurisdicción: SINPE, SPEI, ACH, etc.).
- **Modelo:** aggregate `PaymentOrder` (`Initiated`, `Validated`, `Debited`, `SentToRail`, `Settled` o `Returned`) y sagas entre depósitos y préstamos.

### 6.7 Productos y tarifario

- **Catálogo unificado y versionado** con vigencia; cada contrato queda ligado a la versión con que se firmó.
- **Tarifario de comisiones:** evento disparador, fijo, porcentaje o tramos, mínimo y máximo, exoneraciones, impuesto.
- **Mover a producto:** la configuración de mora (`LateFeeConfiguration`) y la política de excedentes (D-05).

### 6.8 Seguridad y auditoría

- OIDC/JWT, roles por oficina y por monto, doble control (condonaciones, reestructuras, cambios de tasa o límite, reversos, reclasificación de excedentes, parámetros) y separación de funciones.
- Cada evento guarda en sus metadatos el usuario autenticado y la aprobación correspondiente.
- Cifrado de datos personales y gestión de secretos.

### 6.9 Regulatorio

Implementado como estrategias por jurisdicción (D-01):
- Reportes al supervisor y a centrales de riesgo.
- Estados financieros con el catálogo oficial.
- Liquidez y calce de plazos.
- Encaje legal.
- Partes relacionadas.
- NIIF 9.
- Transparencia (costo total del crédito).
- Capital regulatorio, si la capacidad lo requiere.

---

## 7. Mapa de contextos objetivo

```
                    ┌────────────────────────────┐
                    │ Jurisdiction & Entity Config│ (D-01, D-02) upstream de todos
                    └─────────────┬──────────────┘
                    ┌─────────────┴──────────────┐
                    │ Party / CIF + KYC           │ (CRM como origen)
                    └─────────────┬──────────────┘
        ┌──────────────┬──────────┴───┬────────────────┬───────────────┐
        ▼              ▼              ▼                ▼               ▼
  Product Catalog  Origination/   Lending          Deposits /       Member Shares
  & Pricing        Underwriting   (Loan,           Account Ledger   (aportaciones)
                   (CRM + Rules)  Revolving)       (estado = eventos)
                                      ▲  ▲               ▲   ▲
                    sagas ────────────┘  │               │   │ PlaceHold / CaptureHold
   Payments / Transfers ─────────────────┴───────────────┘   │
        │ ACL por riel (SINPE / SPEI / ACH)                   │
        ▼                                       Card Authorization ◄─ ACL ─ Novopayment / Nuek / (propio)
   Treasury / Liquidity                         Card Mgmt / Clearing & Disputes

   Credit Risk & Provisioning ◄── eventos de Lending + garantías + Party
   AML Monitoring ◄── eventos de movimientos de todos los contextos
                │
   General Ledger ◄── eventos de TODOS (EventToJournalMapper, exactamente una vez)
                │
   Regulatory Reporting ◄── GL, Risk, Party (estrategias por jurisdicción)

   Operations (BusinessDay / EOD) ── orquesta ──► Lending, Deposits, Shares, Risk, GL
   Identity & Access / Maker-Checker ── transversal
```

**Reglas del mapa:**
- Cada contexto que tiene contratos (Lending, Deposits, Member Shares, Cards, GL) es event-sourced según D-00. Entre contextos solo viajan eventos; nadie lee las tablas de otro contexto para decidir.
- Los procesadores externos y los rieles de pago entran **siempre** a través de una capa de traducción (ACL).
- La contabilidad nunca llama a los dominios; solo consume sus eventos.
- Lending no tiene saldo de efectivo; desembolsa y cobra a través de Deposits o Payments.
- Credit Risk es dueño de la clasificación; deja de escribir en los read models de Lending.

---

## 8. Roadmap (backlog maestro)

> Entre paréntesis va el nombre sugerido del cambio OpenSpec. Se marca `[x]` al archivar el cambio.

### Fase 0: corregir lo existente (prerrequisito de todo)

- [ ] C1, C18 y moneda obligatoria en `Money` (`fix-lending-currency-handling`)
- [ ] C7 y D-08 en su parte mínima: fechas en los eventos, `ApplyEvent` determinista (`deterministic-event-replay`)
- [~] C2, C3 y C12: estado por cuota, antigüedad diaria de mora e interés moratorio diario sobre capital vencido (`installment-level-delinquency`): dominio, job, proyección (`rm_loan_summaries`, `rm_loan_installments`), recálculo del plan tras abono a capital y migración hechos; pendientes las E2E y la prueba manual desde cero (`Docs/manual-pruebas-postman.md`)
- [ ] C4, C6, C16: pagos en mora, cancelación atómica, idempotencia de pagos (`payment-channel-hardening`)
- [x] C8, C13 (violaciones de D-00): el batch enumera desde `event_streams` y el aggregate decide; la clasificación de riesgo se emite como evento; huecos de secuencia en el despachador (`events-as-sole-source-of-truth`)
- [x] Test de arquitectura de conformidad D-00: reconstruir proyecciones y comparar; ningún handler ni job lee `rm_*` para decidir (`d00-conformance-tests`)
- [ ] C17: autenticación y autorización mínima (`api-authentication`)
- [ ] C24: versionar el esquema base (`baseline-schema-migration`)

### Fase 1: fundación del core

- [ ] D-09: estructura de bounded contexts (`bounded-context-structure`), propuesta arquitectónica
- [ ] D-01/D-02: `JurisdictionProfile` y `EntityCapabilities` (`jurisdiction-profile`). Bloqueada por Q-01
- [x] D-08, primer tramo: fecha contable persistida como stream `BusinessDay`, avance controlado, jobs y comandos usando `IBusinessDateProvider` (`business-date`)
- [ ] D-08 completo: `EodRun` y cierre diario orquestado, zona horaria y corte por jurisdicción, feriados y fecha valor (`business-day-and-eod`)
- [ ] D-07: contabilidad general, plantillas contables, contabilizar los préstamos existentes y cuadre diario (`general-ledger`)
- [ ] Party/CIF único con KYC básico y listas de sanciones (`party-cif-kyc`)
- [ ] Catálogo de productos versionado y tarifario (`product-catalog-and-fees`)
- [ ] Roles y doble control (`maker-checker`)

### Fase 2: captación

- [ ] D-06: política de snapshots por tipo de stream y decisiones de saldo en el aggregate (`snapshot-policy-per-stream`)
- [ ] Ahorro a la vista: saldo disponible y contable, retenciones, bloqueos, embargos, impuestos, capitalización (`demand-deposit-account`)
- [ ] D-04: `MemberShareAccount` y migración del capital social actual (`member-share-account`). Bloqueada por Q-04
- [ ] Plazo fijo y ahorro programado (`term-and-programmed-savings`)
- [ ] Transferencias internas, débito automático de cuotas, desembolso a cuenta (`internal-transfers-and-autodebit`)
- [ ] Inactividad, cierre, mancomunadas y menores (`account-lifecycle-and-mandates`)

### Fase 3: préstamos a nivel regulatorio

- [ ] D-05: política de excedentes y reclasificación (`excess-payment-policy`). Bloqueada por Q-05
- [ ] C9-C12: convención de días, redondeo por moneda, suspensión de devengo, mora sobre capital vencido (`interest-accrual-compliance`)
- [ ] C13: contexto Credit Risk con estrategia por jurisdicción y provisiones contabilizadas (`credit-risk-provisioning`)
- [ ] C14, C15: reestructura regulatoria, castigo y recuperación (`restructure-and-chargeoff`)
- [ ] C20-C23: tasa efectiva, seguros, estado de cuenta del revolvente (`lending-transparency-and-insurance`)

### Fase 4: medios de pago y canales (requiere las Fases 1 y 2)

- [ ] Rieles externos por jurisdicción y tesorería (`external-payment-rails`)
- [ ] Ciclo de vida de la tarjeta de débito y adaptador del procesador (`debit-card-management`). Bloqueada por Q-03
- [ ] Autorización con retenciones, clearing, conciliación y disputas (`debit-card-authorization-clearing`)
- [ ] Monitoreo AML transaccional y reportes (`aml-monitoring`)

### Fase 5: escala

- [ ] Reportería regulatoria por jurisdicción (`regulatory-reporting`)
- [ ] Rendimiento: snapshots frecuentes, partición de `stored_events` (`event-store-scaling`)
- [ ] Multi-oficina, cajas y cierre de caja, revaluación cambiaria (`branches-tellers-fx`)
- [ ] (Opcional) Autorizador propio ISO 8583 (`in-house-card-authorizer`)

---

## 9. Preguntas abiertas y respuestas

| ID | Pregunta | Respuesta / estado |
|----|----------|--------------------|
| Q-01 | ¿País y regulador? | **Respondida:** debe funcionar en cualquier país; la jurisdicción es configurable (D-01). **Nueva pregunta derivada:** ¿un despliegue por entidad o **SaaS multi-tenant** (varias entidades en una instancia)? Afecta el esquema (`tenant_id` en streams y tablas), el aislamiento de datos y la reportería. Hay que decidirlo **antes** de `jurisdiction-profile` |
| Q-02 | ¿Tipo de entidad? | **Respondida:** los tres (banco, cooperativa, no supervisada) mediante un perfil de capacidades (D-02) |
| Q-03 | ¿Procesador de tarjetas? | **Parcial:** Novopayment o Nuek como autorizador inicial; autorizador propio en el futuro (D-03). **Pendiente:** elegir proveedor y confirmar con cada uno si soporta el modelo A (autorización en línea contra el core) o el B (saldo espejo), además de su API, la conciliación y los requisitos de certificación |
| Q-04 | ¿Capital social? | **En investigación** (sección 5). **Pendiente:** para cada jurisdicción objetivo: tratamiento contable exigido, tipos de aportación, reglas de rescate (solo al retiro, bloqueo por deuda, plazo, tope anual, mínimo irreducible), compensación contra deudas, distribución de excedentes, y si las aportaciones son garantía automática de préstamos |
| Q-05 | ¿Excedentes de pago? | **Respondida:** configurable por producto y reclasificable a petición del cliente (D-05, modelo Multimoney). **Pendiente:** recálculo retroactivo o prospectivo de intereses al reclasificar; plazo máximo para reclasificar; si requiere doble control; y si hay penalización por pago anticipado según jurisdicción |
| Q-06 | ¿Contabilidad? | Pendiente: plan de cuentas oficial o propio por jurisdicción, contabilidad por oficina o centro de costo, moneda funcional, método de revaluación |
| Q-07 | ¿Intereses? | Pendiente: convención de días por producto, tasas nominales o efectivas, umbral de suspensión de devengo, topes legales (como parámetros de la jurisdicción) |
| Q-08 | ¿Impuestos? | Pendiente: retenciones por tipo de cliente e instrumento, IVA sobre comisiones, exenciones para cooperativas |
| Q-09 | ¿Rieles de pago? | Pendiente: conexión directa o mediante un participante; horarios de corte |
| Q-10 | ¿Productos de ahorro? | Pendiente: para cada tipo, tasas por tramo, capitalización, penalizaciones, montos mínimos, inactividad y fondos no reclamados |
| Q-11 | ¿Doble control? | Pendiente: qué operaciones lo requieren y umbrales por rol |
| Q-12 | ¿AML? | Pendiente: umbrales de reporte, proveedor de listas, frecuencia de actualización KYC por riesgo |
| Q-13 | ¿Canales? | Pendiente: ¿cajas y sucursales físicas o solo canales digitales? |
| Q-14 | ¿Ciclo de vida de la cartera? | **Casi respondida (2026-12-01), ver D-10:** etapas, transiciones, umbrales por política, suspensión del devengo desde cobro administrativo, pagos siempre aceptados, evento de Cobranza futuro, datos del evento judicial, doble control del castigo y reversión por etapa. **Valores iniciales:** mora 30, administrativo 60, judicial 90, castigo 180 días. **Pendiente:** relación con los 5 días de gracia actuales; valores por jurisdicción; tratamiento del interés moratorio y los cargos durante la suspensión; relación con provisiones (C13) y con el reporte de cartera |

---

## Historial de cambios

| Fecha | Cambio |
|-------|--------|
| 2026-11-14 | Versión inicial: diagnóstico, decisiones D-01 a D-09 a partir de las respuestas del negocio (jurisdicción, tipo de entidad, procesador, capital social, excedentes), roadmap |
| 2026-11-14 | Nuevo principio rector D-00 (Smart Contract basado en eventos). D-06 revisada: se descarta la tabla `account_balances` como fuente de decisión. D-07: la contabilidad es event-sourced. C8 y C13 marcados como violaciones de D-00. Roadmap ajustado |
| 2026-12-01 | Nueva pregunta Q-14 (ciclo de vida de la cartera: vigente, vencida, mora, cobro administrativo, cobro judicial, castigada). C15 ampliado. `Default` se aclara como marca de estado sin efectos de separación de cartera |
| 2026-12-01 | Nueva decisión D-10: ciclo de vida de la cartera, con transiciones, umbrales por política, suspensión del devengo desde cobro administrativo y pagos siempre aceptados |
