## Context

`LoanContractAggregate` hoy trata el préstamo como un solo saldo:
- `ApplyPayment` aplica `PaymentWaterfall` sobre los saldos totales (`TotalFees`, `AccruedPenaltyInterest`, `AccruedInterest`, `CurrentBalance`), y `ApplyEvent(PaymentApplied)` suma 1 a `PaymentsMade` y adelanta `NextPaymentDue`, aunque el pago sea parcial (C2).
- `PaymentsMissed` solo suma y mantiene `Delinquent` mientras sea > 0; la guarda `paymentNumber <= PaymentsMissed + PaymentsMade` impide registrar mora de cuotas posteriores.
- `PaymentMissedJob` registra la cuota vencida **al terminar la gracia** con un cargo calculado por `LateFeeConfiguration` (global) y un interés moratorio de una sola vez: `CurrentBalance × tasa × días` (C12). La antigüedad no se reevalúa a diario y el auto-default nunca se dispara (C3).
- `TryAccrueInterest` solo devenga en `Active`.

Restricciones: D-00 (todo sale de eventos; ningún job decide con `rm_*`), D-08 (fecha contable), los eventos ya guardados deben seguir rehidratando, y la prelación configurable por producto se conserva tal cual (decisión del dueño).

## Goals / Non-Goals

**Goals:**
- Estado por cuota con abonos parciales, vencimiento, cargos por mora con gracia, interés moratorio diario sobre capital vencido y salida de mora.
- Prelación por cuota (de la más antigua) con la `PaymentWaterfall` existente; excedente a capital.
- Interés corriente también en mora; antigüedad diaria para riesgo y default.
- Historial de atrasos separado; renombre a `PastDue` con compatibilidad.

**Non-Goals:**
- Adelanto de cuotas y reclasificación de excedentes (D-05, Q-05): siguiente cambio, que se apoya en este.
- Topes legales de tasa moratoria (usura), revolventes, pagos a `Default`.

## Decisions

1. **Estado de cuotas dentro de `LoanContractState`.** `Installments: IReadOnlyList<InstallmentState>` con número, vencimiento, estado y, por componente, lo exigible y lo pagado: interés, capital, interés moratorio, cargo por mora; más `LateFeeCharged` (bool) y `LastPenaltyAccrualDate`. Se inicializa desde `Schedule.Entries` al confirmar el desembolso. *Alternativa descartada:* un `InstallmentAggregate` por cuota; rompe la consistencia del pago, que toca varias cuotas en una transacción.
2. **Eventos.**
   - `PaymentApplied` agrega `Allocations: IReadOnlyList<InstallmentAllocation>` (número de cuota y monto por componente) y `ExcessToPrincipal`. Los totales actuales (`FeePaid`, `InterestPaid`, …) se mantienen como suma.
   - `PaymentMissed` pasa a significar "cuota vencida" (día siguiente al vencimiento), con `LateFeeApplied` y `PenaltyInterestAccrued` en 0 para eventos nuevos.
   - Nuevos: `LateFeeCharged` (cuota, monto; uno por cuota al terminar la gracia) y `PenaltyInterestAccrued` (cuota, capital vencido base, días, monto; uno por fecha contable).
   - `PastDueCured` no se crea: la salida de mora se deriva de `PaymentApplied`, que trae `CuredPastDue` (bool) para el historial.
3. **Aplicación del pago (dominio).** `ApplyPayment` recorre: cuotas `PastDue` de la más antigua a la más reciente; luego la cuota en curso (`Pending`/`Partial` con el vencimiento más próximo); y por cada una aplica `PaymentWaterfall.Apply` con un `LoanPaymentContext` **acotado a lo pendiente de esa cuota**. El sobrante final va a capital (`ExcessToPrincipal`). `PaymentWaterfall` no cambia de interfaz.
4. **Proceso diario de mora** (`PaymentMissedJob`, una corrida por fecha contable), y por préstamo, en el aggregate:
   1. Marca `PastDue` las cuotas no cubiertas cuyo vencimiento es anterior a la fecha contable.
   2. Para cada cuota vencida con días de atraso > `GracePeriodDays`: emite `LateFeeCharged` una sola vez (si el producto lo tiene) y `PenaltyInterestAccrued` por los días desde `max(fin de la gracia, LastPenaltyAccrualDate)` hasta la fecha contable, sobre el capital vencido pendiente (si el producto lo tiene).
   3. Evalúa el auto-default con la antigüedad desde la cuota vencida más antigua.
   Idempotente por fecha contable: si ya se procesó esa fecha, no emite nada.
5. **Configuración de cargos por producto.** En `UnderwritingPolicy`: `PenaltyRate` (existente; 0 = sin interés moratorio) y `LateFeeAmount` (nuevo, monto fijo; 0 = sin cargo). Así se cubren las cuatro combinaciones sin banderas adicionales. `LateFeeConfiguration` (global) deja de usarse para préstamos, como pide la guía ("mover a producto").
6. **Estado del préstamo derivado en `ApplyEvent`.** `PastDue` si hay alguna cuota `PastDue` con pendiente o cargos pendientes; si no, `Active`. Se elimina el uso de `PaymentsMissed` para decidir. `PaymentsMade` = cuotas `Paid`.
7. **Interés corriente en mora.** `TryAccrueInterest` y `AccrueInterest` aceptan `Active` y `PastDue`.
8. **Antigüedad.** `DaysPastDue(asOf)` = días desde el vencimiento de la cuota `PastDue` más antigua (0 sin vencidas). Lo usan `ClassifyRisk` y el auto-default. La categoría la sigue cambiando solo el Job de riesgo.
9. **Historial** en el estado y la proyección: `TotalMissedInstallments`, `MaxDaysPastDue`, `LastPastDueAt`, `LastCuredAt`.
10. **Eventos históricos.** `PaymentApplied` sin `Allocations` se asigna completo a la cuota `PaymentNumber` (comportamiento anterior). `PaymentMissed` antiguo con `LateFeeApplied`/`PenaltyInterestAccrued` > 0 se aplica como cargos de esa cuota. Así los préstamos existentes se reconstruyen y, por ejemplo, el préstamo de prueba con su cuota 3 pagada queda `Active`.
11. **Renombre y catálogo.** `ContractStatus.Delinquent` → `PastDue`; `JsonEventSerializer` acepta `"Delinquent"` como alias al leer. `rm_loan_summaries.status` recibe `CHECK` con el conjunto del enum en la misma migración que actualiza las filas existentes. Sin tabla de catálogo (sería otra fuente de verdad).
12. **Reparto de la cuota (decisión del dueño, 2026-11-23).** Al día, la cuota es **fija** (nivelada): el interés exigible es el **devengado** hasta el vencimiento y el capital = cuota − interés. Al vencer sin cubrirse, la cuota deja de ser fija: queda con el interés y el capital fijados a su vencimiento, más sus cargos por mora; el interés corriente posterior se devenga sobre el capital pendiente y corresponde a la cuota siguiente.
13. **Recálculo tras abono a capital (decisión del dueño).** Se recalcula **en el momento del pago**, dentro del mismo `PaymentApplied` (campo `RecalculatedSchedule`), no en el cierre diario: el devengo de esa noche ya usa el saldo nuevo, no hay plan y saldo incoherentes durante el día y no depende del cierre (`business-day-and-eod`, aún pendiente). La modalidad es un atributo **del préstamo**: `PrepaymentRecalculation` = `ReduceTerm` (por defecto: misma cuota, se eliminan las últimas) o `ReduceInstallment` (mismo plazo, baja la cuota). Se fija al crear el préstamo (opcional en la solicitud) y el cliente puede cambiarla con un comando que emite `PrepaymentRecalculationChanged`.
14. **Proyecciones.** Nueva `rm_loan_installments` (una fila por cuota con estado y montos); `rm_loan_summaries` agrega monto vencido, días de atraso al último evento e historial. Todo con `e.BusinessDate ?? e.OccurredAt`, reconstruible.

## Risks / Trade-offs

- **Tamaño del cambio:** toca el núcleo del pago. Mitigación: pruebas de dominio por escenario de la spec antes de tocar jobs y proyecciones, y `ProjectionReconstructionTests` ampliado.
- **BREAKING del estado:** consumidores que lean `"Delinquent"` (API, mensajes) se rompen. La tarea 1.1 los busca en Gateway, CRM y SharedKernel.
- **Migración:** `CHECK` y renombre en `rm_*` sobre el homelab `credit`, con respaldo previo y `projection/rebuild` después.
