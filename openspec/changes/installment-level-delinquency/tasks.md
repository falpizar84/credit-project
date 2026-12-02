## 1. Preparación y decisiones abiertas

- [x] 1.1 Inventariar usos de `Delinquent`, `PaymentsMissed`, `PaymentsMade`, `NextPaymentDue` y `LateFeeConfiguration` en Domain, Application, Infrastructure, Api, Gateway, CRM y SharedKernel; listar consumidores externos del estado
- [x] 1.2 Resolver con el dueño las preguntas abiertas: interés exigible = devengado con cuota fija al día; recálculo en el pago, `ReduceTerm` por defecto, configurable por préstamo
- [x] 1.3 Respaldo del homelab (`Scripts/backup-homelab-db.sh`) antes de migrar

## 2. Dominio: estados y eventos

- [x] 2.1 Renombrar `ContractStatus.Delinquent` a `PastDue`; alias `"Delinquent"` al deserializar en `JsonEventSerializer`, con prueba
- [x] 2.2 `InstallmentState` y `InstallmentAllocation`; `LoanContractState.Installments` inicializado al confirmar el desembolso
- [x] 2.3 Eventos nuevos `LateFeeCharged` y `PenaltyInterestAccrued`; campos aditivos `Allocations`, `ExcessToPrincipal` y `CuredPastDue` en `PaymentApplied`
- [x] 2.4 `ApplyEvent` para cuotas, estado derivado (`Active`/`PastDue`), `PaymentsMade` = cuotas pagadas, historial; respaldo para eventos históricos (decisión 10)

## 3. Dominio: operaciones

- [x] 3.1 `ApplyPayment` por cuota: vencidas de la más antigua, cuota en curso, excedente a capital, con la `PaymentWaterfall` existente acotada a cada cuota
- [x] 3.2 Vencimiento de cuotas (día siguiente al vencimiento) sin la guarda `PaymentsMissed + PaymentsMade`
- [x] 3.3 Cargos al terminar la gracia: `LateFeeCharged` una vez por cuota y `PenaltyInterestAccrued` diario sobre capital vencido, sin días de gracia, idempotente por fecha contable
- [x] 3.4 Interés corriente en `Active` y `PastDue`
- [x] 3.4a Cuota fija al día: interés exigible = devengado al vencimiento, capital = cuota − interés; cuota vencida conserva sus montos
- [x] 3.4b Recálculo del plan en el pago con abono a capital (`ReduceTerm`/`ReduceInstallment`); atributo `PrepaymentRecalculation` en la creación y comando con `PrepaymentRecalculationChanged`
- [x] 3.5 `DaysPastDue` desde la cuota vencida más antigua; usado por `ClassifyRisk` y el auto-default por umbral
- [x] 3.6 Pruebas de dominio, una por escenario de las specs: dos pagos de 5,000, pago mayor estando al día, vencimiento con pago parcial, gracia sin cargos, moratorio diario desde el día 6, cargo único, producto sin cargos, prelación de la más antigua, cargos antes que la cuota, sobrante a capital, salida de mora, mora posterior, antigüedad, auto-default, rehidratación de históricos

## 4. Aplicación

- [x] 4.1 `UnderwritingPolicy.LateFeeAmount`; `PaymentMissedJob` como proceso diario de mora (vencimiento, cargos, moratorio, default) con la política del producto; retirar `LateFeeConfiguration` del préstamo
- [x] 4.2 `InterestAccrualJob` incluye préstamos `PastDue`; consultas de saldo y payoff con cargos por cuota
- [x] 4.3 Pruebas de los jobs con fecha contable y de payoff en mora

## 5. Infraestructura y proyección

- [x] 5.1 Migración `20261123_InstallmentLevelDelinquency.sql`: `late_fee_amount` en la política; columnas de monto vencido e historial en `rm_loan_summaries`; `Delinquent` → `PastDue` y `CHECK` de estados; aplicada al homelab `credit`
- [x] 5.2 `LoanSummaryProjector` y `DelinquentLoansProjector` desde los eventos (los eventos de mora y pago llevan monto vencido, estado y cuotas pagadas posteriores) con `e.BusinessDate ?? e.OccurredAt`
- [x] 5.3 Ajustar `RiskEndpoints` y filtros con `'Delinquent'`
- [x] 5.4 Extender `ProjectionReconstructionTests`: abonos parciales, mora con cargos, salida de mora y eventos históricos con `"Delinquent"`

## 6. API

- [x] 6.1 `GET /loans/{id}` con monto vencido, días de atraso, historial y modalidad de recálculo; endpoint de cuotas del préstamo; estado `PastDue`
- [x] 6.2 `PrepaymentRecalculation` opcional al crear el préstamo y endpoint para cambiarla
- [x] 6.3 Proyección `rm_loan_installments` (una fila por cuota con estado y montos) y su migración; endpoint de cuotas del préstamo

## 7. Conformidad y verificación

- [x] 7.1 Revisar `D00ConformanceTests`; correr la suite sin E2E (`FullyQualifiedName!~E2E`) sin fallos nuevos
- [ ] 7.2 Las E2E las corre el usuario y comparte el resultado

## 8. Documentación

- [x] 8.1 `CLAUDE.md` (estado por cuota, `PastDue`, proceso diario de mora) y `Docs/guia-core-bancario.md` (C2, C3 y C12 resueltos; roadmap)
- [x] 8.2 `Docs/manual-pruebas-postman.md`: abonos parciales, vencimiento, gracia, cargos, moratorio diario, salida de mora, y registro de correcciones
