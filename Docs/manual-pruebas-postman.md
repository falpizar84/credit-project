# Manual de pruebas manuales (Postman)

Este manual te lleva, día por día, por la vida de cuatro préstamos: se crean, se devengan intereses, se pagan (bien, a medias, tarde o nunca), caen en mora, salen de ella o terminan en incumplimiento. Sirve para comprobar a mano, con Postman y la base de datos, que el sistema se comporta como dice la guía del proyecto.

> Documento vivo: cada hallazgo o corrección se anota al final, en el **Registro de correcciones**, y se aplica en el paso que corresponda.

## Cómo funciona este manual

- **Se lee y se hace de arriba abajo.** Cada día de prueba es un bloque con tres partes: *qué haces* (en Postman), *qué deberías ver* y, cuando hace falta, *cómo confirmarlo en la base*.
- **Casi todo se comprueba en Postman**, con dos consultas (`GET`): el resumen del préstamo y el detalle de sus cuotas. La base de datos se usa solo para mirar los eventos, que son la fuente de la verdad.
- **El sistema tiene su propio calendario.** No usa el reloj del ordenador, sino una *fecha contable* que **solo avanza cuando tú lo pides**. Así puedes probar en minutos lo que en la vida real tomaría meses. Esa fecha **no se puede devolver**: si te equivocas, hay que limpiar y empezar otra vez (ver «Antes de empezar»).
- **Las proyecciones llegan con retraso.** Cuando haces algo, los eventos se guardan al instante, pero las consultas (`GET`) leen tablas que se actualizan unos 5 segundos después. Espera ~6 segundos antes de consultar.

## Antes de empezar

1. **Limpia los datos de prueba** (solo si quieres empezar de cero; ya está hecho el 2026-11-24): `Scripts/reset-homelab-test-data.sh --yes`. Hace un respaldo, borra préstamos, eventos y proyecciones y conserva productos, políticas, clientes y socios.
2. **Reinicia la API** con el código nuevo (`dotnet run --project Src/Core/CreditSystem.Api/CreditSystem.Api.csproj`). Apunta a la base `credit` del homelab y tiene la fecha contable en modo manual.
3. **Configura el cobro por mora.** Por defecto la política no cobra nada por atraso, y entonces no verías ningún cargo. Ejecuta esto en la base `credit` (ya está aplicado el 2026-11-24; la tasa es anual en %):
   ```sql
   update underwriting_policies set penalty_rate = 36, late_fee_amount = 500 where id = 'default';
   ```
   Con esto, el atraso cobra un cargo fijo de 500 por cuota y un interés moratorio de 36 % anual sobre lo vencido, después de 5 días de gracia. A los 90 días de atraso el préstamo pasa a incumplimiento (*default*).
4. **Variables de Postman:** `baseUrl` = `http://localhost:5048/api/v1`; `customerId` = `a1b2c3d4-0000-0000-0000-000000000001` (María González, socia activa); `productId` = `60e5b95c-d6af-49cf-b0d0-4d777dbcc359` (Microcrédito). Además tendrás cuatro variables para los ids de los préstamos: `idPuntual`, `idParcial`, `idMoroso`, `idIncumplido`.
5. **Confirma la fecha contable:** `GET {{baseUrl}}/admin/business-date`. Este manual supone que hoy es **24 de noviembre de 2026**. Si tu fecha es otra, las fechas de abajo cambian pero la lógica es la misma: calcula cada una sumando los mismos días.

## Los cuatro préstamos

Los cuatro son de 100,000 colones a 12 meses (método francés). Cada uno prueba una cosa:

| Nombre | Qué prueba | Qué le hacemos |
|---|---|---|
| **Puntual** | Pagos al día y abono a capital reduciendo el plazo | Paga cada cuota completa; en la segunda paga 20,000 de más |
| **Parcial** | Pago en dos partes y abono a capital reduciendo la cuota | Se crea con la opción de reducir la cuota; paga la primera cuota en dos partes; en la segunda paga 20,000 de más |
| **Moroso** | Mora, cargos y salida de mora | No paga la primera cuota; después paga una parte y luego todo lo vencido |
| **Incumplido** | Incumplimiento por antigüedad | Nunca paga |

Estas son las fechas contables por las que vamos a pasar (la primera cuota vence un mes después de crear el préstamo):

| Fecha | Qué pasa ese día |
|---|---|
| 24-nov-2026 | Se crean y desembolsan los cuatro préstamos |
| 25-nov-2026 | Primer devengo de interés |
| 23-dic-2026 | Parcial paga la mitad de su primera cuota |
| 24-dic-2026 | Vence la primera cuota. Puntual la paga completa; Parcial paga el resto |
| 25-dic-2026 | Moroso e Incumplido quedan en mora |
| 3-ene-2027 | Ya pasó la gracia: aparecen cargos. Moroso paga una parte y luego todo lo vencido |
| 24-ene-2027 | Vence la segunda cuota. Puntual y Parcial pagan 20,000 de más |
| 3-abr-2027 | Incumplido pasa a *default* |
| (cualquiera) | Riesgo, reconstrucción de proyecciones, cancelación total |

### La rutina de cada día

Cada día de prueba empieza igual, y **siempre en este orden** (el interés que se cobra en un pago es el devengado, así que hay que devengar antes de pagar):

1. **Avanzar la fecha:** `POST {{baseUrl}}/admin/business-date/advance` con `{ "toDate": "AAAA-MM-DD", "reason": "prueba" }`. Solo hacia adelante: la misma fecha o una anterior da error 400.
2. **Devengar interés de todos los préstamos:** `POST {{baseUrl}}/admin/jobs/interest-accrual`.
3. **Desde el 25-dic, revisar atrasos:** `POST {{baseUrl}}/admin/jobs/payment-missed`.

Si saltas muchos días de una vez, los procesos se ponen al día en una sola corrida; no hace falta avanzar día por día.

## Paso a paso

### Día 1 — 24 de noviembre de 2026: crear los préstamos

**Qué haces**

Vas a crear **cuatro préstamos idénticos** y a desembolsarlos. Los nombres (Puntual, Parcial, Moroso, Incumplido) son solo etiquetas para que sepas, en los días siguientes, cuál vas a pagar y cuál no. Ahora los cuatro se crean igual.

**A. Crear un préstamo.** `POST {{baseUrl}}/loans` con este cuerpo:
```json
{ "externalCustomerId": "{{customerId}}", "productId": "{{productId}}",
  "amount": 100000, "currency": "CRC", "termMonths": 12,
  "amortizationMethod": "French", "rateType": "Fixed" }
```
Responde 201 y trae el id del préstamo. Cópialo a la variable de Postman que corresponde. Repite esto **cuatro veces**, en este orden:

| Vez | Se llamará | Variable donde guardas el id | Cuerpo |
|---|---|---|---|
| 1 | Puntual | `idPuntual` | el de arriba |
| 2 | Parcial | `idParcial` | el de arriba **más** el campo `"prepaymentRecalculation": "ReduceInstallment"` (es lo único distinto: cambia cómo se recalcula el plan al abonar de más; se usa en el Día 8) |
| 3 | Moroso | `idMoroso` | el de arriba |
| 4 | Incumplido | `idIncumplido` | el de arriba |

Si haces `GET /loans/{id}` de inmediato y da 404, es normal: espera unos segundos.

**B. Desembolsar cada uno** (los cuatro, dos llamadas por préstamo):
1. `POST {{baseUrl}}/loans/<id>/disburse` con `{ "disbursementMethod": "WIRE", "destinationAccount": "CR0000000001" }`. Queda en `Disbursing` (el desembolso está instruido, falta confirmarlo).
2. `POST {{baseUrl}}/loans/<id>/confirm-disbursement` con `{ "confirmedBy": "tester" }`. Pasa a `Active`.

Haz primero A y B con Puntual, y recién después crea los demás. Así Puntual ya está activo cuando creas los otros, y verás que a los otros tres se les suma un punto a la tasa (regla de préstamos activos).

**Qué deberías ver** (espera ~6 s y haz `GET {{baseUrl}}/loans/{id}` de cada uno)

- Los cuatro en estado `Active`, con `principal` y `currentBalance` de 100,000 y `paymentsMade` en 0.
- La tasa de interés (`interestRate`) de Parcial, Moroso e Incumplido es **un punto mayor** que la de Puntual. Es la regla de préstamos activos: si el cliente ya tiene un préstamo activo, el nuevo lleva un punto más. Nunca rechaza el préstamo, solo sube la tasa.
- `prepaymentRecalculation` es `ReduceInstallment` en Parcial y `ReduceTerm` en los otros.
- `GET {{baseUrl}}/loans/{id}/installments` muestra las 12 cuotas en estado `Pending`. Anota la fecha y el monto de la primera cuota de cada préstamo: deberían ser 24-dic-2026 (y el monto cambia entre Puntual y los demás por la diferencia de tasa).

**Cómo confirmarlo en la base** (pega el id del préstamo):
```sql
select version, event_type, event_data->>'businessDate' as fecha_contable
from stored_events where stream_id = '<id del préstamo>' order by version;
```
Debes ver cuatro eventos, en este orden: `ContractCreated`, `ContractApproved`, `LoanDisbursed`, `DisbursementConfirmed`. Todos llevan la fecha contable 2026-11-24.

### Día 2 — 25 de noviembre: el primer interés

**Qué haces**

1. Antes de avanzar la fecha, prueba el endpoint de un solo préstamo: `POST {{baseUrl}}/admin/loans/{{idPuntual}}/accrue-interest`. Debe responder `skipped: true` (hoy no hay nada que devengar: es el mismo día del desembolso).
2. Haz la rutina con la fecha **2026-11-25** (solo los pasos 1 y 2). Cada paso se llama **una sola vez**: el primero mueve la fecha de todo el sistema y el segundo devenga a los cuatro préstamos a la vez.
3. Repite `POST .../admin/loans/{{idPuntual}}/accrue-interest`. Debe responder `skipped: true` otra vez, porque ya se devengó ese día.

**Qué deberías ver**

- `GET /loans/{id}`: `accruedInterest` es el interés de un día (aproximadamente 100,000 × tasa ÷ 365).
- En la base, cada préstamo tiene **un solo** `InterestAccrued` nuevo con fecha contable 2026-11-25. Repetir el devengo no crea más eventos.

### Día 3 — 23 de diciembre: Parcial paga la mitad de su cuota

**Qué haces**

1. Rutina con la fecha **2026-12-23** (pasos 1 y 2). El devengo cubre de una sola vez todos los días desde el 25-nov.
2. Mira la primera cuota de Parcial: `GET {{baseUrl}}/loans/{{idParcial}}/installments`. El campo `pending` es lo que falta pagar de esa cuota.
3. Paga la **mitad** de ese monto: `POST {{baseUrl}}/loans/{{idParcial}}/payments`
   ```json
   { "amount": <la mitad de pending>, "currency": "CRC", "paymentMethod": "ACH", "referenceNumber": "PARCIAL-1" }
   ```
   Métodos válidos: `ACH`, `Wire`, `Check`, `Card`, `Cash`. Debe responder 200.

**Qué deberías ver**

- Las cuotas de Parcial: la primera queda en `Partial` (se ve lo pagado y lo que falta); las demás siguen `Pending`.
- `GET /loans/{idParcial}`: `paymentsMade` sigue en **0**. Un pago menor que la cuota no la da por pagada.
- Estado del préstamo `Active`.

### Día 4 — 24 de diciembre: vence la primera cuota

**Qué haces**

1. Rutina con la fecha **2026-12-24** (pasos 1 y 2).
2. **Puntual** paga su primera cuota exacta: consulta `GET .../loans/{{idPuntual}}/installments`, toma el `pending` de la cuota 1 y paga ese monto (`referenceNumber`: `PUNTUAL-1`).
3. **Parcial** paga lo que falta: el nuevo `pending` de su cuota 1 (`referenceNumber`: `PARCIAL-2`).
4. Moroso e Incumplido **no pagan**.

**Qué deberías ver**

- Puntual y Parcial: cuota 1 en `Paid`, `paymentsMade` = 1, estado `Active`. Parcial tiene ahora dos pagos.
- `GET {{baseUrl}}/loans/{{idPuntual}}/payments` muestra el pago con la **fecha contable** (24-dic), no la fecha real de hoy, y cómo se repartió: primero comisiones, luego interés, luego capital.
- `nextPaymentDate` apunta a la cuota 2 (24-ene-2027).
- Moroso e Incumplido siguen `Active`: la cuota vence hoy, y se considera atrasada desde el día siguiente.

### Día 5 — 25 de diciembre: entran en mora

Una cuota que llega al día siguiente de su vencimiento sin estar pagada completa queda **vencida**, y el préstamo pasa a `PastDue` (en mora). Los cargos todavía no se cobran: hay 5 días de gracia.

**Qué haces**

1. Rutina completa (los tres pasos) con la fecha **2026-12-25**.
2. Repite `POST .../admin/jobs/payment-missed` el mismo día: no debe cambiar nada.

**Qué deberías ver**

- `GET /loans/{idMoroso}` y `GET /loans/{idIncumplido}`: estado **`PastDue`**, `paymentsMissed` = 1, `overdueAmount` igual a la cuota 1 sin pagar, `pastDueSince` = 2026-12-24. `totalFees` sigue en 0 (aún no hay cargos).
- Las cuotas de esos dos: la cuota 1 en `PastDue`.
- Puntual y Parcial siguen `Active`.
- `GET {{baseUrl}}/delinquent-loans` (la lista de morosos) muestra a Moroso e Incumplido y no a los otros dos.
- En la base, cada moroso tiene un evento `PaymentMissed` (sin cargos). El segundo `payment-missed` del día no agregó nada.

### Día 6 — 3 de enero de 2027: terminó la gracia, aparecen los cargos

**Qué haces**

1. Rutina completa con la fecha **2027-01-03**.

**Qué deberías ver**

- En Moroso e Incumplido: `totalFees` = 500 (el cargo fijo, una sola vez por cuota) y `overdueAmount` mayor que antes: ahora incluye la cuota, el cargo fijo y el interés moratorio.
- En el detalle de cuotas, la cuota 1 muestra `lateFeePending` y `penaltyInterestPending` con valores.
- El interés moratorio se calcula **por cada día posterior a la gracia** (del 29-dic al 3-ene), pero como saltaste varios días en una sola corrida se registra en **un solo evento** que cubre todo ese periodo.
- El interés normal también sigue corriendo en mora.
- En la base, cada moroso tiene un `LateFeeCharged` y un `PenaltyInterestAccrued` (con `periodStart` = 2026-12-29 y `periodEnd` = 2027-01-03; su monto es el capital vencido × 36 % ÷ 365 × los días del periodo). Si corrieras los procesos día por día habría un evento por día. Repetir los procesos el mismo día no agrega eventos.
- Puntual y Parcial siguen sin cargos.

### Día 7 — 3 de enero: Moroso paga una parte y luego todo lo vencido

Es el mismo día contable: no hace falta avanzar la fecha.

**Qué haces**

1. Anota el `overdueAmount` actual de Moroso (`GET /loans/{idMoroso}`).
2. Paga **la mitad**: `POST {{baseUrl}}/loans/{{idMoroso}}/payments` con `referenceNumber` `MOROSO-1`.
3. Consulta de nuevo. Después paga **todo el `overdueAmount` que quede** (`MOROSO-2`).

**Qué deberías ver**

- Después del pago parcial: Moroso **sigue** `PastDue`, y `overdueAmount` bajó. El pago se aplicó a la cuota vencida más antigua en este orden: cargo fijo, interés moratorio, interés de la cuota y capital. La cuota 1 queda `Partial`.
- Después de pagar todo lo vencido: Moroso vuelve a **`Active`**, `overdueAmount` = 0, `pastDueSince` vacío y `lastCuredAt` = 2027-01-03. `paymentsMissed` **no baja** (es historial) y `maxDaysPastDue` conserva el máximo.
- Ya no aparece en la lista de morosos.
- Si pagas de más, lo que sobra reduce el capital.

### Día 8 — 24 de enero de 2027: abono a capital

Cuando un pago cubre la cuota y todo lo vencido y todavía sobra dinero, lo que sobra **reduce el capital** y el plan de cuotas se recalcula en ese mismo pago. Cómo se recalcula depende de cada préstamo:

- **Reducir plazo** (Puntual, por defecto): la cuota se mantiene y se eliminan las últimas cuotas. El plazo baja solo si el sobrante alcanza para quitar cuotas completas; con un sobrante pequeño el plazo sigue igual y solo se achica la última cuota.
- **Reducir cuota** (Parcial): el plazo se mantiene y baja el monto de todas las cuotas que faltan.

**Qué haces**

1. **Antes de pagar**, guarda el detalle de cuotas de Puntual y de Parcial (`GET .../installments`): es tu «antes».
2. Rutina con la fecha **2027-01-24** (pasos 1 y 2).
3. Puntual y Parcial pagan cada uno la cuota 2 **más 20,000** (toma el `pending` de la cuota 2 y súmale 20,000; referencias `PUNTUAL-2` y `PARCIAL-3`).

**Qué deberías ver**

- En ambos, el pago aplica la cuota 2 y los 20,000 restantes van a capital (`currentBalance` baja por el capital pagado más 20,000).
- **Puntual:** `termMonths` baja de 12; las cuotas que quedan conservan el monto y la última es menor.
- **Parcial:** `termMonths` sigue en 12 y **todas** las cuotas restantes bajan de monto (compáralas con tu «antes»).
- En la base, el evento `PaymentApplied` de ese pago trae `excessToPrincipal` cercano a 20,000 y la lista `recalculatedEntries` con las cuotas nuevas. Un pago de exactamente la cuota no trae esa lista.
  ```sql
  select version, event_data->>'excessToPrincipal' as sobrante, event_data->>'termMonthsAfter' as plazo_despues,
         event_data->>'nextPaymentAmount' as proxima_cuota
  from stored_events where stream_id = '<id del préstamo>' and event_type = 'PaymentApplied' order by version;
  ```
- Si quieres cambiar la opción de un préstamo: `PUT {{baseUrl}}/loans/{id}/prepayment-recalculation` con `{ "mode": "ReduceInstallment" }` (o `ReduceTerm`). Responde 204; 404 si no existe; 422 si el préstamo no está activo ni en mora.

### Día 9 — 3 de abril de 2027: incumplimiento

**Qué haces**

1. Rutina completa con la fecha **2027-04-03** (son unos 100 días después del primer vencimiento).

**Qué deberías ver**

- **Incumplido** pasa a **`Default`**: cumplió más de 90 días de atraso desde su cuota vencida más antigua (el umbral de la política). En la base tiene un evento `ContractDefaulted`. Ojo: hoy `Default` es solo una marca de estado. Todavía no separa la cartera (no pasa a cobro administrativo o judicial, no suspende el interés corriente ni sale del reporte de cartera activa); esas etapas están pendientes (pregunta Q-14 de la guía).
- Puntual, Parcial y Moroso también aparecen en mora (`PastDue`), porque en estos 70 días no pagaron las cuotas siguientes. Es lo esperado, y ninguno llega a *default* porque su cuota vencida más antigua es de menos de 90 días.

> Esta expectativa se dedujo del código y no se ha visto en una corrida real: si no cuadra, anótalo.

### Día 10 — cualquier fecha: cierre

- **Riesgo.** `GET {{baseUrl}}/loans/risk-summary` responde 200. La categoría de riesgo la cambia un proceso diario programado a las 02:00 UTC (`Jobs:RiskClassification:RunTime`); no hay endpoint para correrlo a mano, así que para probarlo cambia esa hora en `appsettings.Development.json` a unos minutos adelante y reinicia la API. También puedes reclasificar a mano con `PUT {{baseUrl}}/loans/{id}/risk-category`. Debe quedar un evento `LoanRiskCategoryChanged` y `riskCategory` actualizado en el préstamo.
- **Cancelación total.** `POST {{baseUrl}}/loans/{{idPuntual}}/payoff` con `{ "paymentMethod": "ACH" }`. Aunque esté en mora, incluye los cargos. Debe quedar `PaidOff` con saldo 0.
- **Reconstruir las proyecciones** (siguiente sección).

## Prueba aparte: reconstruir las proyecciones no cambia nada

Las tablas de consulta (`rm_*`) son una copia derivada de los eventos y se pueden borrar y reconstruir. Aquí compruebas que, reconstruidas, quedan **exactamente iguales**.

1. Guarda `GET /loans/{id}` y `GET /loans/{id}/payments` de uno de los préstamos.
2. `POST {{baseUrl}}/admin/projection/rebuild` (200).
3. Espera unos 10 segundos y repite las dos consultas.

Debes ver los mismos datos. `GET {{baseUrl}}/admin/projection/failures` debe devolver una lista vacía, y la cantidad de eventos en la base no cambia (el rebuild nunca los toca). Para confirmar que las proyecciones están al día:
```sql
select p.projector_name, p.last_sequence, (select max(sequence) from stored_events) as max_sequence
from projection_checkpoints p order by 1;
```
Cada `last_sequence` debe ser igual a `max_sequence`.

## Prueba aparte: crédito revolvente

Los jobs revolventes no se han medido ni ejercitado con datos reales; este flujo los cubre, con fechas contables.

Para verificar cada paso usa estas dos consultas (cambia `<creditId>` por el id de la línea):

Eventos de la línea:
```sql
select version, event_type, event_data->>'businessDate' as fecha_contable
from stored_events where stream_id = '<creditId>' order by version;
```
Estado proyectado (resumen, movimientos y estados de cuenta):
```sql
select status, credit_limit, current_balance, available_credit, accrued_interest, pending_fees,
       last_statement_date, next_statement_date, payment_due_date, current_minimum_payment,
       consecutive_missed_payments, last_interest_accrual_date, version
from rm_revolving_credit_summaries where credit_line_id = '<creditId>';
select transaction_type, amount, balance_after, description, transaction_date
from rm_revolving_transactions where credit_line_id = '<creditId>' order by transaction_date, created_at;
select statement_date, due_date, previous_balance, purchases, payments, interest_charged, new_balance, minimum_payment, is_paid
from rm_revolving_statements where credit_line_id = '<creditId>' order by statement_date;
```

En los pasos, «los eventos» es la primera consulta y «el resumen» la segunda.


1. `POST {{baseUrl}}/revolving-credits`
```json
{ "externalCustomerId": "{{customerId}}", "creditLimit": 500000, "currency": "CRC",
  "interestRate": 24, "minimumPaymentPercentage": 5, "billingCycleDay": 15, "gracePeriodDays": 5 }
```
   Guarda el id como `creditId`.

   **Verifica:** `event_streams` una fila `RevolvingCredit`; los eventos con `<creditId>` → v1 `CreditLineCreated`. el resumen (~6 s): `status = Pending`, `credit_limit = 500000`, `current_balance = 0`, `available_credit = 500000`.
2. `POST /revolving-credits/{{creditId}}/activate`

   **Verifica:** los eventos → `CreditLineActivated` (`fecha_contable` = fecha actual). el resumen: `status = Active`, `activated_at` = fecha contable, `next_statement_date` definida.
3. `POST /revolving-credits/{{creditId}}/draw` → `{ "amount": 100000, "currency": "CRC", "description": "Compra de prueba" }`

   **Verifica:** los eventos → `FundsDrawn`. el resumen: `current_balance = 100000`, `available_credit = 400000`; la segunda consulta muestra una transacción `Draw` con `balance_after = 100000`.
4. **Devengo:** `POST {{baseUrl}}/admin/revolving-credits/{{creditId}}/accrue-interest`
   - Con la fecha contable del día de la activación: `skipped: true` (sin evento nuevo en los eventos).
   - Avanza la fecha 1 día y repite: `skipped: false`, interés de 1 día → los eventos: `RevolvingInterestAccrued`; el resumen: `accrued_interest` > 0 y `last_interest_accrual_date` = nueva fecha.
   - Repetir el mismo día: `skipped: true` (sin evento nuevo).
5. **Estado de cuenta:** avanza la fecha contable hasta pasar el día de corte (15) y llama `POST {{baseUrl}}/admin/revolving-credits/{{creditId}}/generate-statement` (usa la fecha contable como fecha del estado). Esperado: 200 con `StatementDate` = fecha contable, `NewBalance` y `MinimumPayment`.

   **Verifica:** los eventos → `StatementGenerated`. el resumen (tercera consulta): una fila con `statement_date` = fecha contable, `previous_balance = 0`, `purchases = 100000`, `interest_charged` = el interés devengado, `new_balance` = suma, `minimum_payment` ≈ 5 % del saldo, `is_paid = false`; en el resumen, `last_statement_date`, `payment_due_date` y `current_minimum_payment` actualizados.
6. **Pago:** `POST /revolving-credits/{{creditId}}/payments` → `{ "amount": 20000, "currency": "CRC", "paymentMethod": "ACH" }`. La fecha del pago es la fecha contable.

   **Verifica:** los eventos → `RevolvingPaymentApplied`; si el pago cubre el mínimo, también `RevolvingStatementSettled` (el estado queda `is_paid = true`). el resumen: `current_balance` bajó 20000 (primero a interés y comisiones); transacción `Payment` con `transaction_date` = fecha contable.
7. Tras ~6 s: `GET /revolving-credits/{{creditId}}`, `/transactions`, `/statements` deben coincidir con las consultas el resumen.
8. **Mora:** sin pagar el mínimo del siguiente estado, avanza la fecha pasada su vencimiento más la gracia y corre `POST /admin/jobs/revolving-payment-missed`. Esperado: 200; el estado vencido se registra una sola vez aunque repitas el job el mismo día contable.

   **Verifica:** los eventos → un `RevolvingPaymentMissed`; el resumen: `consecutive_missed_payments = 1`. Repetir el job: **sin evento nuevo**.
9. **Jobs:** `POST /admin/jobs/revolving-interest-accrual`, `/statement-generation`, `/revolving-payment-missed`. Esperado: 200 y sin duplicar estado de cuenta ni devengo en la misma fecha contable (los eventos sin eventos repetidos para la misma `fecha_contable`).
10. `GET /loans/customer/{{customerId}}` **no** debe mostrar la línea revolvente como préstamo (equivale a `Catalog_DoesNotReturnLoansForRevolvingType`).

    **Verifica:** `rm_loan_summaries` no tiene fila con el id de la línea; `event_streams` la tiene con `stream_type = 'RevolvingCredit'`.

> No se ha verificado aún si `activate` sigue el mismo patrón de confirmación que el desembolso del préstamo: anótalo en el registro si aparece.

## Qué reportar si algo falla

Dime: el día del manual, el endpoint, el código HTTP, el cuerpo de la respuesta y el resultado del `GET /loans/{id}` del préstamo afectado (y la consulta de eventos si la tienes). Los casos más sensibles son la reconstrucción de proyecciones (que los datos sean iguales después), los procesos revolventes sin duplicar y que la línea revolvente no aparezca como préstamo.

## Registro de correcciones

| Fecha | Paso | Hallazgo | Corrección |
|---|---|---|---|
| 2026-11-16 | A2 | El préstamo quedaba en `Disbursing` y el devengo no hacía nada | `/disburse` solo instruye; falta `confirm-disbursement` para pasar a `Active` |
| 2026-11-16 | A3 | El devengo el mismo día del desembolso no suma | Periodo de 0 días; ahora se prueba avanzando la fecha contable (change `business-date`) |
| 2026-11-16 | A3 | La respuesta mostró `accruedInterest: 0.00` con periodo `2026-11-16` → `2026-11-16` | Esperado (periodo de 0 días); verificar el devengo real al día siguiente. Pendiente decidir si el endpoint expone `skipped` |
| 2026-11-16 | A4 | `paymentMethod: "TRANSFER"` no es válido | Los valores del enum son `ACH`, `Wire`, `Check`, `Card`, `Cash`; el manual usa `ACH` |
| 2026-11-16 | A3 | El endpoint manual de devengo persistía un evento de interés cero y usaba `DateTime.UtcNow` | Ahora usa `TryAccrueInterest` con la fecha contable y devuelve `skipped` con la razón |
| 2026-11-16 | Preparación | Base `credit` del homelab limpiada para empezar de cero | Se borraron eventos, streams, snapshots, outbox, proyecciones `rm_*`, auditoría, garantías, idempotencia, checkpoints y los 40 clientes/socios E2E. Se conservan catálogos (productos, política, tasas, contador de socios), 8 clientes reales y el socio María González. Los ids de pruebas anteriores ya no existen y la fecha contable se reabre con la fecha de hoy. Respaldo previo: `credit-20261116-154202.dump` |
| 2026-11-16 | Todos | El manual solo decía qué responde cada endpoint | Cada paso lista ahora qué tablas verificar y qué debe verse en ellas (consultas reutilizables Q1–Q10) |
| 2026-11-16 | Verificación | Algunas expectativas del manual se dedujeron del código y no se han visto en una corrida real (cascada exacta del pago, `collection_status` inicial, columnas del revolvente tras estado de cuenta) | Si una tabla no coincide con lo escrito, anótalo aquí: puede ser un error del manual o del proyector |
| 2026-11-16 | Q3 | `next_payment_date` y `next_payment_amount` en null en `rm_loan_summaries` | `PaymentSchedule.Entries` solo tenía getter y se deserializaba vacío (el evento sí guardaba las cuotas). Afectaba también a la rehidratación del agregado (mora y pagos). Corregido con `[JsonInclude]`; prueba `PaymentScheduleSerializationTests`. Tras reiniciar la API, `POST /admin/projection/rebuild` rellena los préstamos existentes |
| 2026-11-16 | A4 | `next_payment_date` / `next_payment_amount` no cambiaban tras un pago | No dependen de ningún job: el agregado sí avanzaba a la cuota siguiente pero el evento `PaymentApplied` no la llevaba y el proyector no tocaba esas columnas. Ahora `PaymentApplied` trae `NextPaymentDueDate` y `NextPaymentAmount` (nulos si no quedan cuotas) y `LoanSummaryProjector` las aplica. Los pagos ya registrados antes no las tienen y conservan el valor previo |
| 2026-11-20 | A6 | `GET /loans/{id}` no mostraba `riskCategory` aunque el evento y `rm_loan_summaries.risk_category` eran correctos | `LoanSummaryResponse` no incluía los campos de riesgo. Ahora devuelve `riskCategory` y `estimatedProvision` |
| 2026-11-20 | Flujo B | Pasos confusos: no decía qué probar ni cómo saber que el job funcionó con `rm_*` vacía | Reescrito con objetivo, preparación (avanzar 1 día para que haya devengo pendiente), verificación clave en Q1 y qué reportar si falla |
| 2026-11-20 | Flujo B | Seguía confuso: dependía de una carrera contra el rebuild (que termina en segundos) y el job no hacía nada | Rediseñado sin carrera: se vacía `rm_loan_summaries` con `truncate`, se corre el job y se comprueba el `InterestAccrued` nuevo en Q1; luego se reconstruye y se compara |
| 2026-11-23 | Flujo B | Escenario del job con `truncate` aún demasiado complejo | Simplificado a rebuild y comparar Q3/Q4; la prueba de que los jobs no leen `rm_*` queda a cargo de `D00ConformanceTests` |
| 2026-11-23 | A5 | La mora no se curaba al pagar, el pago parcial contaba como cuota y los cargos de mora se calculaban una sola vez sobre el saldo total | Cambio `installment-level-delinquency`: estado por cuota, estado `PastDue` (antes `Delinquent`), cargos desde que termina la gracia (interés moratorio diario sobre capital vencido y cargo fijo por cuota), prelación por cuota, salida de mora al cubrir lo vencido e historial de atrasos. Se aplicó la migración `20261123_InstallmentLevelDelinquency.sql` en el homelab; hacer `projection/rebuild` para ver el estado nuevo de los préstamos existentes |
| 2026-11-23 | A4b | No había forma de que el abono a capital recalculara el plan | El pago que sobra de la cuota y la mora reduce capital y recalcula las cuotas futuras en el mismo evento: `ReduceTerm` (por defecto, misma cuota y menos cuotas) o `ReduceInstallment` (mismo plazo y cuota menor), por préstamo; se elige al crear (`prepaymentRecalculation`) o con `PUT /loans/{id}/prepayment-recalculation`. Columna nueva `prepayment_recalculation` (migración `20261123_InstallmentLevelDelinquency.sql`, ya reaplicada en el homelab) |
| 2026-11-23 | A5b | No había forma de ver el estado de cada cuota | `GET /loans/{id}/installments` devuelve el plan con estado (`Pending`, `Partial`, `Paid`, `PastDue`), lo pagado, lo pendiente y los cargos por cuota; sale de la tabla nueva `rm_loan_installments` (migración `20261123_InstallmentLevelDelinquency.sql`). Tras el `projection/rebuild` se llena para los préstamos existentes |
| 2026-11-23 | Preparación | La política `default` tiene `penalty_rate = 0` y `late_fee_amount = 0`: con el manual anterior nunca se verían cargos de mora | Nuevo paso de configuración por SQL (36 % anual y cargo fijo 500) antes de empezar |
| 2026-11-23 | Preparación | Pruebas con datos de corridas anteriores mezclaban eventos del modelo viejo con el nuevo | Base limpiada con el nuevo `Scripts/reset-homelab-test-data.sh --yes` (hace respaldo, conserva catálogos y clientes). Respaldo previo: `credit-20261123-163402.dump` |
| 2026-11-23 | Flujo A | Un solo préstamo no alcanza para probar parcial, mora, cura, default y las dos modalidades de recálculo, y la fecha no retrocede | Nueva sección «Escenario completo»: cuatro préstamos (L1–L4) y una línea de tiempo por hitos H0–H10; los pasos A3–A5b indican en qué préstamo y hito se hacen |
| 2026-11-23 | A5 | Pedía avanzar día por día hasta la gracia y hasta los 90 días | El job de mora se pone al día en una sola corrida (cargo fijo e interés moratorio de todos los días), así que se avanza por hitos |
| 2026-11-23 | A4/A5 | Pagar sin devengar antes no refleja el interés real de la cuota (interés exigible = devengado) | En cada hito se corre `interest-accrual` antes de pagar |
| 2026-11-23 | Flujo D | Decía que la regla rechaza al superar un máximo | `ActiveLoansRule` solo suma +1 punto a la tasa si hay un préstamo activo; nunca rechaza. Reescrito |
| 2026-11-23 | Q3/Q8/Q11 | Q3 no traía las columnas de mora; no había consulta de cuotas; `days_overdue` parecía diario | Q3 ampliada, nueva Q11 (`rm_loan_installments`) y nota: `days_overdue` es el del último evento de mora o pago |
| 2026-11-24 | Todo | El manual era confuso: consultas Q1–Q11 al inicio, códigos (L1, H4, V1, Q3) y mucho SQL; había que subir y bajar | Reescrito en prosa, por días con fechas reales, con nombres en vez de códigos (Puntual, Parcial, Moroso, Incumplido) y verificando con `GET /loans/{id}` y `GET /loans/{id}/installments`; el SQL queda solo para mirar eventos. Base limpiada de nuevo con el reset (respaldo `credit-20261124-102901.dump`) y política de mora ya aplicada |
| 2026-11-24 | Día 8 | Decía que con `ReduceTerm` el plazo bajaba con 3 000 de abono; en una corrida real, un sobrante de 616,48 dejó el plazo en 12 y solo bajó la última cuota (de 9 383,52 a 6 402,79) | `ReduceTerm` solo quita cuotas cuando el sobrante alcanza para cuotas completas; el manual usa cuota + 20 000 y explica los dos casos |
| 2026-11-24 | Día 9 | Decía que L1 y L2 seguían `Active` y que L3 «ya habría salido de mora» al saltar a V1 + 100 días | Al saltar sin pagar, todos tienen cuotas vencidas nuevas y quedan `PastDue`; solo Incumplido llega a `Default`. Deducido del código, por confirmar |
| 2026-11-27 | Día 6 | Decía que había varios `PenaltyInterestAccrued` (uno por día); en la corrida real hay uno solo por moroso | Es un evento por corrida que cubre todos los días del periodo (`periodStart`–`periodEnd`); el cálculo sí es diario. Manual corregido |
