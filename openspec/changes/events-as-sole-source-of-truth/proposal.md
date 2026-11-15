## Why

El principio rector D-00 de `Docs/guia-core-bancario.md` establece que los eventos son la única fuente de verdad y que solo el aggregate reconstruido desde su stream decide. Hoy el código lo viola en dos puntos: los jobs financieros (devengo, mora, ajuste de tasa, clasificación de riesgo, estados de cuenta) **eligen y filtran contratos con las tablas `rm_*`**, que son eventualmente consistentes, y la clasificación de riesgo **escribe directo sobre `rm_loan_summaries` sin emitir ningún evento**. Además, el `ProjectionDispatcherWorker` puede saltarse eventos (huecos de `sequence` con transacciones concurrentes). Es el prerrequisito de todo lo demás: ningún contexto nuevo (cuentas, contabilidad, tarjetas) debe construirse sobre esta base. Corresponde a los hallazgos C8 y C13 de la guía.

## What Changes

- Los jobs batch dejan de consultar `rm_*` para elegir contratos. Enumeran los contratos desde `event_streams` (por `stream_type`) a través de un nuevo puerto de catálogo de streams, cargan cada aggregate y es el aggregate quien decide si le aplica la operación, según su estado reconstruido.
- Los jobs afectados son: `InterestAccrualJob`, `PaymentMissedJob`, `RateAdjustmentJob`, `RiskClassificationJob`, `RevolvingInterestAccrualJob`, `StatementGenerationJob` y `RevolvingPaymentMissedJob`.
- La clasificación de riesgo pasa a ser una decisión del aggregate: `LoanContractAggregate` emite `LoanRiskCategoryChanged` (el evento ya existe en `Models/` pero no se emite). Un proyector actualiza `rm_loan_summaries`. Se elimina `IRiskClassificationRepository.UpdateRiskCategoryAsync` y su `UPDATE` directo.
- El `ProjectionDispatcherWorker` no avanza el checkpoint más allá de un hueco de `sequence` mientras puedan existir transacciones sin confirmar. Se define cómo se manejan los eventos que fallan sin perder el orden.
- La reclasificación manual (`PUT /api/loans/{loanId}/risk-category`) deja de decidir con la proyección y de aplicar la regla "solo degradación" dentro del endpoint: pasa a un comando de Aplicación que carga el aggregate, el cual valida la regla y emite `LoanRiskCategoryChanged` con `IsManual = true`. El contrato HTTP no cambia.
- Se agrega una prueba de arquitectura de conformidad con D-00: ningún handler ni job lee `rm_*` para decidir, y vaciar y reconstruir todas las proyecciones no cambia el resultado de ningún comando.
- **BREAKING (interno):** se eliminan de `ILoanQueryService` y `IRevolvingCreditQueryService` los métodos usados por los jobs para decidir (`GetActiveLoansForAccrualAsync`, `GetLoansWithOverduePaymentsAsync`, `GetLoansForRiskClassificationAsync`, `GetActiveVariableRateLoansAsync`, `GetActiveForInterestAccrualAsync`, `GetDueForStatementAsync`, `GetUnpaidStatementsAsync`). Los demás métodos de las consultas siguen siendo de solo lectura para API y pantallas.

Fuera de alcance (tienen su propio cambio en la Fase 0 de la guía):
- La lógica de mora por cuota y el default automático (C2, C3), que depende de `installment-level-delinquency`.
- El uso de `DateTime.UtcNow` dentro de `ApplyEvent` y las fechas contables (C7), que corresponde a `deterministic-event-replay`.
- La moneda por defecto de `Money` (C1, C18).

## Capabilities

### New Capabilities

- `event-sourced-decision-integrity`: reglas de conformidad con D-00: las decisiones con efecto económico las toma el aggregate reconstruido desde su stream, los contratos se enumeran desde `event_streams` y las proyecciones son prescindibles y reconstruibles.

### Modified Capabilities

- `loan-risk-classification`: la reclasificación de riesgo es una decisión del aggregate que emite `LoanRiskCategoryChanged`; el read model se actualiza solo por proyección.
- `projection-dispatcher`: el checkpoint no avanza más allá de huecos de `sequence` con transacciones en curso, y se precisa el tratamiento de eventos que fallan para no perder orden ni eventos.

## Impact

- **Dominio** (`CreditSystem.Domain`): `LoanContractAggregate` agrega una operación de clasificación de riesgo y su `ApplyEvent`; el evento `LoanRiskCategoryChanged` pasa a emitirse. Nuevo puerto `IContractStreamCatalog` (o equivalente) en las abstracciones.
- **Aplicación** (`CreditSystem.Application`): los siete jobs de `Job/` cambian su fuente de candidatos; se retiran métodos de `ILoanQueryService` e `IRevolvingCreditQueryService`.
- **Infraestructura** (`CreditSystem.Infrastructure`): implementación del catálogo sobre `event_streams`; `LoanQueryService`, `RevolvingCreditQueryService` y `RiskClassificationRepository` pierden las consultas de decisión; `ProjectionDispatcherWorker` y `PostgresEventStore.GetEventsSinceSequenceAsync` cambian el manejo de huecos de `sequence`; nuevo proyector (o ampliación de `LoanSummaryProjector`) para `LoanRiskCategoryChanged`.
- **Base de datos:** no cambia el esquema; el catálogo usa las columnas existentes de `event_streams`. Si el manejo de huecos requiere una consulta nueva, es de solo lectura (ver `design.md`).
- **API:** sin cambios de contrato. Los endpoints de consulta siguen leyendo proyecciones.
- **Rendimiento:** los jobs pasan de una consulta a `rm_*` a cargar cada aggregate (snapshot + eventos). Es más costoso por corrida y se mide en el diseño.
- **Pruebas:** nuevas pruebas de dominio para la clasificación de riesgo, pruebas de aplicación para los jobs con candidatos obsoletos o ausentes en la proyección, pruebas de integración para el catálogo y el despachador, y la prueba de conformidad D-00. Los E2E los corre el usuario.
