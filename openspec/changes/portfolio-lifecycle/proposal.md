## Why

El negocio definió el ciclo de vida de la cartera de crédito (D-10 de `Docs/guia-core-bancario.md`, 2026-12-01): vigente, vencida, en mora, cobro administrativo, cobro judicial y castigada. Hoy el sistema solo distingue `Active`, `PastDue` y `Default`, y `Default` es una marca de estado sin efectos de negocio: no registra gestión de cobro ni proceso judicial, no hay castigo (C15) ni suspensión del interés corriente por etapa (C11), y no hay forma de sacar un crédito del reporte de cartera activa. Es una pieza central de la gestión de cartera y no debe quedar sin definir.

## What Changes

- **Etapa de cartera** (`PortfolioStage`) como dimensión propia del aggregate, derivada de eventos y separada del estado del contrato: `Current` (vigente), `Overdue` (vencida), `Delinquent` (en mora), `AdministrativeCollection`, `JudicialCollection`, `WrittenOff` (castigada).
- **Etapas automáticas (vigente, vencida, en mora).** Las calcula el proceso diario de mora según los días de atraso de la cuota vencida más antigua. La gracia de 5 días y sus cargos (cargo fijo, interés moratorio) **no cambian**: los umbrales de etapa clasifican por encima de eso. En mora desde 30 días.
- **Cobro administrativo.** El crédito queda **elegible** a los 60 días. Un gestor lo asigna con un comando que registra quién, cuándo y a quién; también puede asignarse antes del umbral. Un cierre explícito de la gestión (con responsable) lo regresa a la etapa que corresponda por días. La Cobranza como contexto propio no existe todavía: este cambio deja el punto de entrada en el aggregate para que un evento de ese contexto lo dispare más adelante.
- **Cobro judicial.** Un evento de proceso judicial formal, con número de expediente, despacho o juzgado, fecha de presentación y abogado o gestor responsable. Elegible desde los 90 días. Cierre explícito con responsable.
- **Cartera castigada.** Doble control: un usuario solicita el castigo y otro, distinto, lo aprueba; elegible desde los 180 días. Es un reconocimiento contable: la obligación del deudor sigue y **no vuelve a vigente**.
- **Intereses en suspenso.** Desde cobro administrativo se suspende el devengo del interés corriente.
- **Pagos siempre aceptados.** Se aceptan en todas las etapas. En castigada se registran como **recuperación** con marca propia para contabilidad. **BREAKING:** hoy `ApplyPayment` rechaza el pago en `Default`.
- **Reversión.** De mora se vuelve a vigente solo al cubrir todo lo vencido. Cobro administrativo y judicial exigen cierre explícito; el pago no los saca solo.
- **Umbrales en la política** (`UnderwritingPolicy`): mora 30, administrativo 60, judicial 90, castigo 180 días, configurables por producto y jurisdicción.
- **BREAKING:** `Default` deja de ser una etapa de negocio. El umbral `AutoDefaultThresholdDays` y el comando `POST /loans/{id}/default` se retiran; los eventos históricos `ContractDefaulted` se siguen leyendo: el contrato queda `PastDue` y su etapa se recalcula por días de atraso (ver `design.md`).
- **Reportes.** Los créditos en cobro administrativo, judicial y castigada salen del conteo de cartera activa y se informan por etapa.

## Capabilities

### New Capabilities
- `loan-portfolio-lifecycle`: etapas de cartera, umbrales por política, transiciones automáticas y por evento, cobro administrativo, cobro judicial, castigo con doble control, suspensión del interés corriente, pagos y recuperaciones por etapa, reversión y reportes por etapa.

### Modified Capabilities
- `loan-contract`: el pago se acepta en todas las etapas (antes se rechazaba en `Default`); se retira el default automático y manual en favor de las etapas.
- `underwriting-policy`: nuevos parámetros de umbral por etapa; se retira `AutoDefaultThresholdDays`.

## Impact

- **Dominio:** `LoanContractState` (etapa y datos de gestión), `LoanContractAggregate` (`ProcessDelinquency` calcula etapa; comandos de asignación, cierre, proceso judicial, solicitud y aprobación de castigo; suspensión del devengo; pagos en cualquier etapa), eventos nuevos (cambio de etapa, gestión administrativa, proceso judicial, castigo, recuperación), `ContractStatus` (`Default` y `WrittenOff` dejan de usarse), `UnderwritingPolicy`.
- **Aplicación:** nuevos comandos y handlers; `PaymentMissedJob` emite el cambio de etapa; `InterestAccrualJob` omite créditos con interés suspendido; retiro de `DefaultContractCommand`.
- **Infraestructura:** proyectores (`LoanSummaryProjector`, `LoanPortfolioProjector`, `DelinquentLoansProjector`), migración con columna de etapa y `CHECK` actualizado, alias de lectura de eventos históricos.
- **API:** endpoints de asignación y cierre de cobro administrativo, registro de proceso judicial y su cierre, solicitud y aprobación de castigo; `GET /loans/{id}` con etapa; retiro de `/default`.
- **Documentación:** `Docs/guia-core-bancario.md` (C11 y C15 parcialmente resueltos), `Docs/manual-pruebas-postman.md` (Día 9).
- **Fuera de alcance:** el contexto de Cobranza (gestores, carteras de cobro, campañas), provisiones contables y su reporte (C13), roles y autenticación reales (C17), contabilidad del castigo y de la recuperación (Q-06), reestructura regulatoria (C14), valores por jurisdicción distintos de los iniciales.
