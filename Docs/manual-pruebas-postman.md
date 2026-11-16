# Manual de pruebas manuales (Postman)

Equivalente manual de las E2E de xUnit (que escriben directo en la base, sin HTTP). Sirve para validar D-00 y el flujo de préstamos y revolventes contra una API local.

> Documento vivo: cada corrección o hallazgo se agrega al **Registro de correcciones** del final y se aplica en el paso afectado.

## Preparación

- **API local:** `dotnet run --project Src/Core/CreditSystem.Api/CreditSystem.Api.csproj`. Con `appsettings.Development.json` apunta al homelab (`credit`): lo que crees es dato real de desarrollo.
- **Respaldo previo (recomendado):** `Scripts/backup-homelab-db.sh`.
- **Variables de Postman:**

| Variable | Valor |
|---|---|
| `baseUrl` | `http://localhost:5048/api/v1` |
| `customerId` | `a1b2c3d4-0000-0000-0000-000000000001` (María González, socia activa) |
| `productId` | `60e5b95c-d6af-49cf-b0d0-4d777dbcc359` (Microcrédito: 10 000–500 000 CRC, 1–24 meses) |
| `loanId`, `creditId` | se llenan con las respuestas |

- **Tiempo:** el despachador de proyecciones corre cada 5 s. Tras cada comando espera ~6 s antes de un `GET`.

## Fecha contable (business-date)

La fecha de negocio ya **no** es el reloj del servidor: es la fecha contable, un stream de eventos `BusinessDay`. Los jobs, los comandos y los endpoints `accrue-interest` deciden con ella.

- `GET {{baseUrl}}/admin/business-date` → fecha vigente, modo de avance (`Manual` o `FollowSystemClock`), hora de corte y último avance.
- `POST {{baseUrl}}/admin/business-date/advance` → `{ "toDate": "2026-12-16", "reason": "prueba de devengo" }`. Solo hacia adelante; la misma fecha o una anterior da 400. Se puede saltar varios días de una vez.
- **Modos:** en ambos puedes avanzar a mano. En `FollowSystemClock` (por defecto, transitorio hasta el cierre diario) un worker solo avanza la fecha cuando el reloj real la supera: nunca la retrocede ni pisa una fecha que adelantaste. Para pruebas conviene `BusinessDate:AdvanceMode = Manual` en `appsettings.Development.json`, así el reloj real no mueve la fecha.
- Las fechas son por día: el corte es medianoche de Costa Rica (UTC-6), configurable con `BusinessDate:CutoffUtcOffsetHours`.
- Las fechas contables avanzadas **no se pueden revertir**. Haz el respaldo (`Scripts/backup-homelab-db.sh`) antes de saltar muchos días sobre la base `credit`.

## Flujo A: préstamo

**A1. Crear contrato** `POST {{baseUrl}}/loans`
```json
{ "externalCustomerId": "{{customerId}}", "productId": "{{productId}}",
  "amount": 100000, "currency": "CRC", "termMonths": 12,
  "amortizationMethod": "French", "rateType": "Fixed" }
```
- Esperado: 201. Guarda el id como `loanId`. Si lo rechaza, el cuerpo trae la regla (score, DTI, monto, préstamos activos).
- Prueba D-00: `GET /loans/{{loanId}}` justo después puede dar 404 ~5 s y luego aparece. Es correcto: el comando no depende de la proyección.

**A2. Desembolsar** (dos pasos)

1. `POST {{baseUrl}}/loans/{{loanId}}/disburse`
```json
{ "disbursementMethod": "WIRE", "destinationAccount": "CR0000000001" }
```
   Esperado: 200, estado **`Disbursing`** (desembolso instruido, pendiente de confirmar).
2. `POST {{baseUrl}}/loans/{{loanId}}/confirm-disbursement`
```json
{ "confirmedBy": "tester" }
```
   Esperado: 200; tras ~6 s el `GET /loans/{{loanId}}` muestra **`Active`**.

- Pendientes de confirmar: `GET {{baseUrl}}/loans/pending-disbursement`.
- Si el banco falla: `POST /loans/{{loanId}}/fail-disbursement` con `{ "reason": "..." }`.

> Notación: **D0** es la fecha contable el día en que creas el contrato (`GET /admin/business-date`). El calendario de pagos arranca en D0 y la primera cuota vence un mes después (C19 de la guía: aún no arranca en el desembolso). Consulta las cuotas con `GET {{baseUrl}}/loans/{{loanId}}/documents/amortization-table`.

**A3. Devengo de interés** `POST {{baseUrl}}/admin/loans/{{loanId}}/accrue-interest`

| Paso | Acción | Esperado |
|---|---|---|
| 1 | Con la fecha contable = D0 | `skipped: true`, razón "Ya devengado…" (periodo de 0 días) |
| 2 | `POST /admin/business-date/advance` a D0 + 1 día, y volver a llamar | `skipped: false`, `periodStart` = D0, `periodEnd` = D0 + 1, interés de 1 día |
| 3 | Llamarlo otra vez el mismo día contable | `skipped: true` (idempotente por fecha) |
| 4 | Avanzar a D0 + 30 días y llamarlo | interés de 29 días (desde el último devengo) |

- Solo actúa si el estado es `Active`; en `Disbursing` responde `skipped: true` con el estado como razón.
- Verifica en SQL que cada evento guarda la fecha contable aparte de la hora real:
  `select event_type, version, occurred_at, event_data->>'businessDate' as business_date from stored_events where stream_id = '<loanId>' order by version;`

**A4. Pago** `POST {{baseUrl}}/loans/{{loanId}}/payments`
```json
{ "amount": 10000, "currency": "CRC", "paymentMethod": "ACH", "referenceNumber": "PAY-001" }
```
- Métodos válidos: `ACH`, `Wire`, `Check`, `Card`, `Cash`.
- Avanza la fecha contable al vencimiento de la 1ª cuota (D0 + 1 mes) y paga ese día. Esperado: 200; tras ~6 s, `GET /loans/{{loanId}}/payments` muestra una fila con **fecha de pago = la fecha contable** (no la de hoy) y `GET /loans/{{loanId}}` trae el saldo menor y la fecha del último pago.

**A5. Mora y jobs** (sin pagar la 2ª cuota)
1. Avanza la fecha contable a la fecha de la 2ª cuota + 10 días (la gracia de la política `default` es de unos 5 días).
2. `POST {{baseUrl}}/admin/jobs/interest-accrual` → 200.
3. `POST {{baseUrl}}/admin/jobs/payment-missed` → 200.
4. Tras ~6 s: `GET {{baseUrl}}/delinquent-loans` incluye tu `loanId` (estado `Delinquent`, ~10 días de atraso, interés de mora si la política lo define).
5. Si lo corres otra vez el mismo día contable, no duplica la cuota incumplida.
6. Sigue avanzando hasta superar el umbral de default de la política (`AutoDefaultThresholdDays`, p. ej. 90 días): el contrato pasa a `Default`.
7. Antes de pagar, con la fecha en D0 y el préstamo al día: `GET {{baseUrl}}/delinquent-loans` no lo incluye.

**A6. Riesgo**
- `GET {{baseUrl}}/loans/risk-summary` → 200.
- `PUT {{baseUrl}}/loans/{{loanId}}/risk-category` (cuerpo según `RiskEndpoints`; ver Swagger). Esperado: se registra como evento.

## Flujo B: D-00 (decisiones sin proyecciones)

1. Anota `GET /loans/{{loanId}}` y `GET /loans/{{loanId}}/payments`.
2. `POST {{baseUrl}}/admin/projection/rebuild` → 200 (vacía `rm_*`, reinicia checkpoints).
3. Antes de que termine el replay: `POST {{baseUrl}}/admin/jobs/interest-accrual` → 200 sin error (los jobs leen `event_streams`, no `rm_*`). Con pocos datos el replay puede terminar antes y no se nota.
4. Espera ~10 s y repite los `GET` del paso 1: **mismos valores** (lo que valida `ProjectionReconstructionTests`).
5. `GET {{baseUrl}}/admin/projection/failures` → lista vacía.

## Flujo C: crédito revolvente

Los jobs revolventes no se han medido ni ejercitado con datos reales; este flujo los cubre, ahora con fechas contables.

1. `POST {{baseUrl}}/revolving-credits`
```json
{ "externalCustomerId": "{{customerId}}", "creditLimit": 500000, "currency": "CRC",
  "interestRate": 24, "minimumPaymentPercentage": 5, "billingCycleDay": 15, "gracePeriodDays": 5 }
```
   Guarda el id como `creditId`.
2. `POST /revolving-credits/{{creditId}}/activate`
3. `POST /revolving-credits/{{creditId}}/draw` → `{ "amount": 100000, "currency": "CRC", "description": "Compra de prueba" }`
4. **Devengo:** `POST {{baseUrl}}/admin/revolving-credits/{{creditId}}/accrue-interest`
   - Con la fecha contable del día de la activación: `skipped: true`.
   - Avanza la fecha 1 día y repite: `skipped: false`, interés de 1 día. Repetir el mismo día: `skipped: true`.
5. **Estado de cuenta:** avanza la fecha contable hasta pasar el día de corte (15) y llama `POST {{baseUrl}}/admin/revolving-credits/{{creditId}}/generate-statement` (usa la fecha contable como fecha del estado). Esperado: 200 con `StatementDate` = fecha contable, `NewBalance` y `MinimumPayment`.
6. **Pago:** `POST /revolving-credits/{{creditId}}/payments` → `{ "amount": 20000, "currency": "CRC", "paymentMethod": "ACH" }`. La fecha del pago es la fecha contable.
7. Tras ~6 s: `GET /revolving-credits/{{creditId}}`, `/transactions`, `/statements`. Esperado: disponible menor al límite, un estado de cuenta, un pago aplicado con fecha contable.
8. **Mora:** sin pagar el mínimo del siguiente estado, avanza la fecha pasada su vencimiento más la gracia y corre `POST /admin/jobs/revolving-payment-missed`. Esperado: 200; el estado vencido se registra una sola vez aunque repitas el job el mismo día contable.
9. **Jobs:** `POST /admin/jobs/revolving-interest-accrual`, `/statement-generation`, `/revolving-payment-missed`. Esperado: 200 y sin duplicar estado de cuenta ni devengo en la misma fecha contable.
10. `GET /loans/customer/{{customerId}}` **no** debe mostrar la línea revolvente como préstamo (equivale a `Catalog_DoesNotReturnLoansForRevolvingType`).

> No se ha verificado aún si `activate` sigue el mismo patrón de confirmación que el desembolso del préstamo: anótalo en el registro si aparece.

## Flujo D: regla de préstamos activos

- Repite A1 + A2 (con confirmación) varias veces con el mismo `customerId`.
- Esperado: al superar el máximo de la política `default`, A1 rechaza con el motivo de `ActiveLoansRule`.
- Solo cuentan como activos los desembolsados/confirmados.
- Se liberan con `POST /loans/{id}/payoff` (`{ "paymentMethod": "ACH" }`).

## Qué reportar si algo falla

Endpoint, código HTTP y cuerpo de la respuesta. Casos más sensibles: B3/B4, C8, C9.

## Registro de correcciones

| Fecha | Paso | Hallazgo | Corrección |
|---|---|---|---|
| 2026-11-16 | A2 | El préstamo quedaba en `Disbursing` y el devengo no hacía nada | `/disburse` solo instruye; falta `confirm-disbursement` para pasar a `Active` |
| 2026-11-16 | A3 | El devengo el mismo día del desembolso no suma | Periodo de 0 días; ahora se prueba avanzando la fecha contable (change `business-date`) |
| 2026-11-16 | A3 | La respuesta mostró `accruedInterest: 0.00` con periodo `2026-11-16` → `2026-11-16` | Esperado (periodo de 0 días); verificar el devengo real al día siguiente. Pendiente decidir si el endpoint expone `skipped` |
| 2026-11-16 | A4 | `paymentMethod: "TRANSFER"` no es válido | Los valores del enum son `ACH`, `Wire`, `Check`, `Card`, `Cash`; el manual usa `ACH` |
| 2026-11-16 | A3 | El endpoint manual de devengo persistía un evento de interés cero y usaba `DateTime.UtcNow` | Ahora usa `TryAccrueInterest` con la fecha contable y devuelve `skipped` con la razón |
