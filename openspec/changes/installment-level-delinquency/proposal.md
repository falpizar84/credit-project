## Why

El préstamo no lleva el estado de cada cuota: cualquier pago, aunque sea parcial, suma una cuota a `PaymentsMade` y adelanta la próxima fecha (hallazgo C2 de `Docs/guia-core-bancario.md`). La mora se marca con un contador que nunca baja, así que un préstamo que pagó su cuota vencida queda en mora para siempre. El interés moratorio se calcula una sola vez sobre el saldo total (C12), la antigüedad de mora no se evalúa a diario (C3) y el interés corriente deja de devengarse en mora. Son errores conceptuales y operativos que bloquean el adelanto de cuotas (D-05), la clasificación de riesgo con días reales y el default automático.

## What Changes

- **Estado por cuota.** Cada cuota del plan lleva su estado (`Pending`, `Partial`, `Paid`, `PastDue`) y lo pagado y pendiente de cada componente (interés, capital, interés moratorio, cargo por mora).
- **Pago parcial antes del vencimiento.** Se abona a la cuota en curso: dos pagos de 5,000 cubren una cuota de 10,000. La cuota cuenta como pagada solo cuando se cubre completa.
- **Cuota vencida.** Al día siguiente del vencimiento, la cuota no cubierta pasa a `PastDue` y el préstamo entra en mora, sea por impago o por pago parcial.
- **Cargos por mora, desde que termina la gracia** (`GracePeriodDays`, sin cobro retroactivo):
  - **Interés moratorio diario** sobre el capital vencido, en cada día contable de mora.
  - **Cargo por mora fijo,** uno por cuota vencida.
  - Configurables por producto: ninguno, uno, el otro o ambos.
- **Prelación.** Se usa la prelación configurable que ya existe (cargos → interés moratorio → interés → capital), aplicada **cuota por cuota, desde la más antigua**.
- **Excedente.** En esta primera fase, lo que sobra después de cubrir lo exigible va a capital. Cuando el préstamo está al día, el pago que excede la cuota en curso también va a capital. El adelanto de cuotas se construye en un cambio posterior (D-05, Q-05).
- **Cuota fija al día con interés devengado.** El interés exigible es el devengado; el capital es la cuota menos ese interés. Vencida, la cuota conserva sus montos más los cargos.
- **Recálculo del plan tras abono a capital,** en el mismo pago: `ReduceTerm` por defecto o `ReduceInstallment`, elegible por el cliente en cada préstamo.
- **Salida de mora.** El préstamo vuelve a `Active` cuando no quedan cuotas `PastDue` ni cargos por mora pendientes. No se agrega ningún estado intermedio.
- **El interés corriente sigue devengándose en mora** sobre el capital pendiente.
- **Antigüedad de mora diaria** desde la cuota impaga más antigua. La usan la clasificación de riesgo (sin cambio de regla; la corre el Job diario) y el default automático por umbral de días (C3).
- **Historial de atrasos separado del estado:** total de cuotas vencidas, máximo de días de atraso, fecha del último atraso y fecha de la última salida de mora.
- **BREAKING:** `ContractStatus.Delinquent` se renombra a `PastDue` ("en mora"). Los eventos ya guardados con `"Delinquent"` se siguen leyendo. Los estados son un conjunto cerrado y las tablas `rm_*` lo exigen con `CHECK`.

## Capabilities

### New Capabilities
- `loan-installment-delinquency`: estado por cuota, abonos parciales, cuota vencida, cargos por mora con gracia, interés moratorio diario, prelación por cuota, excedente a capital, salida de mora, antigüedad diaria e historial.

### Modified Capabilities
- `loan-contract`: aplicación de pagos (por cuota), devengo de interés (también en mora), registro de cuota vencida (renombre `Delinquent` → `PastDue`, sin cargos inmediatos) y auto-default por antigüedad diaria.

## Impact

- **Dominio:** `ContractStatus`, `LoanContractState` (estado de cuotas e historial), `LoanContractAggregate` (pago, devengo, vencimiento, cargos, días de atraso), eventos nuevos y campos aditivos en `PaymentApplied`/`PaymentMissed`, `PaymentWaterfall` (aplicación por cuota), `UnderwritingPolicy` (configuración de cargos).
- **Aplicación:** `PaymentMissedJob` pasa a ser el proceso diario de mora (vencimiento, cargos, interés moratorio, default); `InterestAccrualJob` también devenga en mora; `RiskClassificationJob` con días reales; consultas de saldo y payoff.
- **Infraestructura:** proyectores (`LoanSummaryProjector`, `DelinquentLoansProjector`, nueva `rm_loan_installments`), alias de `Delinquent` en `JsonEventSerializer`, migración en `Src/Core/CreditSystem.Infrastructure/Migrations/`, `RiskEndpoints`.
- **API:** `GET /loans/{id}` con monto vencido e historial; consulta de cuotas; el estado sale como `PastDue`.
- **Fuera de alcance:** adelanto de cuotas y reclasificación de excedentes (D-05/Q-05), topes legales de tasa moratoria, préstamos revolventes, pagos a préstamos en `Default`.
