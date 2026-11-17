# Manual de pruebas manuales (Postman)

Equivalente manual de las E2E de xUnit (que escriben directo en la base, sin HTTP). Sirve para validar D-00, la fecha contable y el flujo de préstamos y revolventes contra una API local.

> Documento vivo: cada corrección o hallazgo se agrega al **Registro de correcciones** del final y se aplica en el paso afectado.

## Cómo verificar (léelo primero)

Cada paso trae un bloque **Verifica en la base**. Conéctate con DataGrip a la base `credit` del homelab y usa las consultas Q1–Q10 de abajo, cambiando `<loanId>` por el id real. La regla de fondo es D-00:

1. **Primero los eventos** (`stored_events`, `event_streams`): aparecen en cuanto la API responde. Son la verdad.
2. **Después las proyecciones** (`rm_*`): aparecen ~6 s más tarde, cuando el despachador las alcanza. Si pasados ~15 s no están, hay un problema de proyección: revisa `projection_failures` y Q6.
3. **Las dos deben contar la misma historia.** Si los eventos dicen una cosa y el `rm_*` otra, el error está en el proyector.
4. Cada evento nuevo debe traer **`fecha_contable`** (`event_data->>'businessDate'`) distinta de la **hora real** (`occurred_at`) cuando has avanzado la fecha. Los eventos viejos no la traen (ese es el respaldo histórico).

### Consultas reutilizables

**Q1. Línea de tiempo de un préstamo o línea revolvente** (la consulta más importante)
```sql
select version, event_type, occurred_at as hora_real,
       event_data->>'businessDate' as fecha_contable
from stored_events where stream_id = '<loanId>' order by version;
```

**Q2. Versión del stream coherente con sus eventos** (`version_stream` debe ser igual a `ultima_version`)
```sql
select s.stream_type, s.version as version_stream, max(e.version) as ultima_version, count(*) as eventos
from event_streams s join stored_events e on e.stream_id = s.stream_id
where s.stream_id = '<loanId>' group by s.stream_type, s.version;
```

**Q3. Resumen proyectado del préstamo**
```sql
select status, principal, current_balance, accrued_interest, accrued_penalty_interest, total_fees,
       payments_made, payments_missed, next_payment_date, next_payment_amount, disbursed_at,
       last_payment_at, last_interest_accrual_date, defaulted_at, risk_category, version
from rm_loan_summaries where loan_id = '<loanId>';
```

**Q4. Historial de pagos proyectado**
```sql
select payment_number, payment_date, total_amount, principal_paid, interest_paid, fees_paid,
       balance_after, payment_method, status, social_capital_contributed
from rm_payment_history where loan_id = '<loanId>' order by payment_number;
```

**Q5. Outbox del préstamo** (un registro por evento publicado)
```sql
select o.destination, o.status, count(*)
from event_outbox o join stored_events e on e.id = o.event_id
where e.stream_id = '<loanId>' group by 1, 2;
```

**Q6. Las proyecciones están al día** (cada `last_sequence` debe igualar `max_sequence`)
```sql
select p.projector_name, p.last_sequence, (select max(sequence) from stored_events) as max_sequence
from projection_checkpoints p order by 1;
select count(*) as fallos_sin_resolver from projection_failures where resolved = false;
```

**Q7. Historia de la fecha contable**
```sql
select e.version, e.event_type, e.occurred_at as hora_real,
       e.event_data->>'previousDate' as desde, coalesce(e.event_data->>'newDate', e.event_data->>'date') as fecha,
       e.event_data->>'advancedBy' as por, e.event_data->>'reason' as motivo
from stored_events e join event_streams s on s.stream_id = e.stream_id
where s.stream_type = 'BusinessDay' order by e.version;
```

**Q8. Morosos y desembolsos pendientes**
```sql
select loan_id, days_overdue, payments_missed, current_balance, total_owed, collection_status from rm_delinquent_loans;
select loan_id, status, disbursement_method, disbursement_instructed_at from rm_pending_disbursements;
```

**Q9. Portafolio agregado**
```sql
select total_loans, active_loans, delinquent_loans, defaulted_loans, paid_off_loans,
       total_principal, total_outstanding, total_interest_accrued, total_collected_principal,
       total_collected_interest from rm_loan_portfolio;
```

**Q10. Línea revolvente proyectada**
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

- **Tiempo:** el despachador de proyecciones corre cada 5 s. Tras cada comando espera ~6 s antes de un `GET` o de consultar un `rm_*`.
- **Estado inicial esperado de la base** (limpiada el 2026-11-16): `stored_events`, `event_streams` y todos los `rm_*` en 0; catálogos presentes (`credit_products` 6, `underwriting_policies` 1, `reference_rates` 1); 8 clientes y 1 socio.

  Confírmalo antes de empezar:
  ```sql
  select (select count(*) from stored_events) as eventos, (select count(*) from event_streams) as streams,
         (select count(*) from rm_loan_summaries) as resumenes, (select count(*) from credit_products) as productos;
  ```

## Fecha contable (business-date)

La fecha de negocio ya **no** es el reloj del servidor: es la fecha contable, un stream de eventos `BusinessDay`. Los jobs, los comandos y los endpoints `accrue-interest` deciden con ella.

- `GET {{baseUrl}}/admin/business-date` → fecha vigente, modo de avance (`Manual` o `FollowSystemClock`), hora de corte y último avance.
- `POST {{baseUrl}}/admin/business-date/advance` → `{ "toDate": "2026-12-16", "reason": "prueba de devengo" }`. Solo hacia adelante; la misma fecha o una anterior da 400. Se puede saltar varios días de una vez.
- **Modos:** en ambos puedes avanzar a mano. En `FollowSystemClock` (por defecto, transitorio hasta el cierre diario) un worker solo avanza la fecha cuando el reloj real la supera: nunca la retrocede ni pisa una fecha que adelantaste. Para pruebas está `BusinessDate:AdvanceMode = Manual` en `appsettings.Development.json`, así el reloj real no mueve la fecha.
- Las fechas son por día: el corte es medianoche de Costa Rica (UTC-6), configurable con `BusinessDate:CutoffUtcOffsetHours`.
- Las fechas contables avanzadas **no se pueden revertir**. Haz el respaldo (`Scripts/backup-homelab-db.sh`) antes de saltar muchos días.

**Verifica en la base (después del primer `GET` y de cada avance):** Q7.
| Tabla | Qué debe verse |
|---|---|
| `event_streams` | Una sola fila con `stream_type = 'BusinessDay'` (la crea el primer `GET` o el primer comando). |
| `stored_events` (Q7) | v1 `BusinessDayOpened` con la fecha de hoy en Costa Rica. Cada avance añade un `BusinessDateAdvanced` con `desde` = fecha anterior, `fecha` = la nueva, `por` = quien llamó (`admin` o el header `X-User-Id`) y el `motivo`. |
| Avance rechazado (fecha igual o anterior) | No se añade ningún evento: el conteo de Q7 no cambia y la API responde 400. |

## Flujo A: préstamo

> Notación: **D0** es la fecha contable el día en que creas el contrato. El calendario de pagos arranca en D0 y la primera cuota vence un mes después (C19 de la guía: aún no arranca en el desembolso). Consulta las cuotas con `GET {{baseUrl}}/loans/{{loanId}}/documents/amortization-table`.

**A1. Crear contrato** `POST {{baseUrl}}/loans`
```json
{ "externalCustomerId": "{{customerId}}", "productId": "{{productId}}",
  "amount": 100000, "currency": "CRC", "termMonths": 12,
  "amortizationMethod": "French", "rateType": "Fixed" }
```
- Esperado: 201. Guarda el id como `loanId`. Si lo rechaza, el cuerpo trae la regla (score, DTI, monto, préstamos activos).
- Prueba D-00: `GET /loans/{{loanId}}` justo después puede dar 404 ~5 s y luego aparece. Es correcto: el comando no depende de la proyección.

**Verifica en la base:**
| Tabla | Cuándo | Qué debe verse |
|---|---|---|
| `stored_events` (Q1) | Al instante | v1 `ContractCreated` y v2 `ContractApproved`, ambos con `fecha_contable` = D0. |
| `event_streams` (Q2) | Al instante | Una fila `LoanContract` con `version_stream = 2 = ultima_version`. |
| `event_outbox` (Q5) | Al instante | Un registro por cada evento (2). El estado puede quedar `Pending` si RabbitMQ no está conectado: no es fallo del flujo. |
| `rm_loan_summaries` (Q3) | **Aún no** (antes de ~5 s) | Cero filas. Esto demuestra que el comando ya terminó sin proyección. |
| `rm_loan_summaries` (Q3) | ~6 s después | `status = Approved`, `principal = current_balance = 100000`, `accrued_interest = 0`, `payments_made = 0`, `next_payment_date` = D0 + 1 mes, `version = 2`. |
| `rm_pending_disbursements` (Q8) | ~6 s después | Una fila con `status = Approved`. |
| `rm_loan_portfolio` (Q9) | ~6 s después | `total_loans = 1`. |
| `projection_checkpoints` (Q6) | ~6 s después | Todos los `last_sequence` igualan `max_sequence`; 0 fallos sin resolver. |

**A2. Desembolsar** (dos pasos)

1. `POST {{baseUrl}}/loans/{{loanId}}/disburse`
```json
{ "disbursementMethod": "WIRE", "destinationAccount": "CR0000000001" }
```
   Esperado: 200, estado **`Disbursing`** (desembolso instruido, pendiente de confirmar).

   **Verifica en la base:**
   | Tabla | Qué debe verse |
   |---|---|
   | `stored_events` (Q1) | v3 `LoanDisbursed` con `fecha_contable` = D0. |
   | `rm_loan_summaries` (Q3) | `status = Disbursing`, `disbursed_at` = D0, `version = 3`. |
   | `rm_pending_disbursements` (Q8) | La misma fila ahora con `status = Disbursing` y el método/cuenta indicados. |

2. `POST {{baseUrl}}/loans/{{loanId}}/confirm-disbursement`
```json
{ "confirmedBy": "tester" }
```
   Esperado: 200; tras ~6 s el `GET /loans/{{loanId}}` muestra **`Active`**.

   **Verifica en la base:**
   | Tabla | Qué debe verse |
   |---|---|
   | `stored_events` (Q1) | v4 `DisbursementConfirmed`. |
   | `event_streams` (Q2) | `version_stream = 4`. |
   | `rm_loan_summaries` (Q3) | `status = Active`, `version = 4`. |
   | `rm_pending_disbursements` (Q8) | **Ya no hay fila** del préstamo (se retira al confirmar). |

- Si el banco falla: `POST /loans/{{loanId}}/fail-disbursement` con `{ "reason": "..." }` → evento `DisbursementFailed`; en `rm_pending_disbursements` la fila vuelve a `status = Approved`.

**A3. Devengo de interés** `POST {{baseUrl}}/admin/loans/{{loanId}}/accrue-interest`

| Paso | Acción | Esperado en la respuesta |
|---|---|---|
| 1 | Con la fecha contable = D0 | `skipped: true`, razón "Ya devengado…" (periodo de 0 días) |
| 2 | `POST /admin/business-date/advance` a D0 + 1 día, y volver a llamar | `skipped: false`, `periodStart` = D0, `periodEnd` = D0 + 1, interés de 1 día |
| 3 | Llamarlo otra vez el mismo día contable | `skipped: true` (idempotente por fecha) |
| 4 | Avanzar a D0 + 30 días y llamarlo | interés de 29 días (desde el último devengo) |

- Solo actúa si el estado es `Active`; en `Disbursing` responde `skipped: true` con el estado como razón.

**Verifica en la base después de cada paso:**
| Paso | `stored_events` (Q1) | `rm_loan_summaries` (Q3) |
|---|---|---|
| 1 (omitido) | **Sin evento nuevo**. Esto confirma que ya no se guardan eventos de interés cero. | Sin cambios. |
| 2 (1 día) | Nuevo `InterestAccrued`; `fecha_contable` = D0 + 1, `hora_real` = ahora (distintas). En `event_data`: `periodStart` = D0, `periodEnd` = D0 + 1. | `accrued_interest` = interés diario (100000 × tasa / 365 aprox.), `last_interest_accrual_date` = D0 + 1. |
| 3 (repetido) | **Sin evento nuevo**. | Sin cambios. |
| 4 (29 días) | Nuevo `InterestAccrued` con `periodStart` = D0 + 1, `periodEnd` = D0 + 30. | `accrued_interest` = suma de los dos devengos (30 días en total). |

También `rm_loan_portfolio` (Q9): `total_interest_accrued` crece lo mismo que `accrued_interest`.

**A4. Pago** `POST {{baseUrl}}/loans/{{loanId}}/payments`
```json
{ "amount": 10000, "currency": "CRC", "paymentMethod": "ACH", "referenceNumber": "PAY-001" }
```
- Métodos válidos: `ACH`, `Wire`, `Check`, `Card`, `Cash`.
- Avanza la fecha contable al vencimiento de la 1ª cuota (D0 + 1 mes) y paga ese día. Esperado: 200.

**Verifica en la base:**
| Tabla | Qué debe verse |
|---|---|
| `stored_events` (Q1) | Nuevo `PaymentApplied` con `fecha_contable` = día del pago (no la fecha real de hoy). En `event_data`: `principalPaid`, `interestPaid`, `newBalance`, `paymentNumber = 1`. |
| `rm_payment_history` (Q4) | Una fila: `payment_number = 1`, **`payment_date` = fecha contable**, `status = completed`, `total_amount = 10000`, `balance_after` = `newBalance` del evento. |
| `rm_loan_summaries` (Q3) | `current_balance` bajó, `accrued_interest` bajó por el `interestPaid`, `payments_made = 1`, `last_payment_at` = fecha contable. |
| `rm_loan_portfolio` (Q9) | `total_collected_principal` y `total_collected_interest` subieron lo pagado. |
| Orden de la cascada | El pago aplica primero a comisiones, luego a interés devengado, luego a capital: `interest_paid` debe agotar el interés devengado antes de que `principal_paid` sea > 0. |

**A5. Mora y jobs** (sin pagar la 2ª cuota)
1. Avanza la fecha contable a la fecha de la 2ª cuota + 10 días (la gracia de la política `default` es de unos 5 días).
2. `POST {{baseUrl}}/admin/jobs/interest-accrual` → 200.
3. `POST {{baseUrl}}/admin/jobs/payment-missed` → 200.
4. Si lo corres otra vez el mismo día contable, no duplica la cuota incumplida.
5. Sigue avanzando hasta superar el umbral de default de la política (`AutoDefaultThresholdDays`, p. ej. 90 días): el contrato pasa a `Default`.
6. Con la fecha en D0 y el préstamo al día, `rm_delinquent_loans` no lo incluye.

**Verifica en la base (tras el paso 3):**
| Tabla | Qué debe verse |
|---|---|
| `stored_events` (Q1) | Nuevo `InterestAccrued` (devengo al día) y nuevo `PaymentMissed` con `daysOverdue` ≈ 10 y `fecha_contable` = la fecha actual. |
| `rm_loan_summaries` (Q3) | `status = Delinquent`, `payments_missed = 1`, `total_fees` subió por la comisión de mora, `accrued_penalty_interest` > 0 si la política define tasa de mora. |
| `rm_delinquent_loans` (Q8) | Una fila del préstamo: `days_overdue` ≈ 10, `payments_missed = 1`, `collection_status` inicial. |
| Repetir el job (paso 4) | `stored_events` **no** gana otro `PaymentMissed` (cuenta igual que antes). |
| Paso 5 (umbral) | `ContractDefaulted` en Q1; `rm_loan_summaries`: `status = Default`, `defaulted_at` = fecha contable; `rm_delinquent_loans` y `rm_pending_disbursements` conservan/retiran según estado. |

**A6. Riesgo**
- `GET {{baseUrl}}/loans/risk-summary` → 200.
- **No hay endpoint para correr el job de clasificación a mano**: lo ejecuta el `RiskClassificationWorker` a la hora `Jobs:RiskClassification:RunTime` (por defecto 02:00 UTC). Para probarlo sin esperar, cambia esa hora en `appsettings.Development.json` a unos minutos adelante y reinicia la API, o usa la reclasificación manual.
- `PUT {{baseUrl}}/loans/{{loanId}}/risk-category` (cuerpo según `RiskEndpoints`; ver Swagger) reclasifica a mano.

**Verifica en la base:**
| Tabla | Qué debe verse |
|---|---|
| `stored_events` (Q1) | Evento `LoanRiskCategoryChanged` (la clasificación es un evento, no una columna escrita por un job) con su `fecha_contable`. |
| `rm_loan_summaries` (Q3) | `risk_category` y `estimated_provision` actualizados. |
| `audit_log` | Solo la reclasificación **manual** deja fila: `select action, entity_id, user_id, details from audit_log order by occurred_at desc;` → `risk.manual.reclassified`. |

## Flujo B: D-00 (decisiones sin proyecciones)

1. Anota Q3 y Q4 del préstamo (resumen y pagos).
2. `POST {{baseUrl}}/admin/projection/rebuild` → 200 (vacía `rm_*`, reinicia checkpoints).
3. Antes de que termine el replay: `POST {{baseUrl}}/admin/jobs/interest-accrual` → 200 sin error (los jobs leen `event_streams`, no `rm_*`). Con pocos datos el replay puede terminar antes y no se nota.
4. Espera ~10 s y repite Q3 y Q4: **mismos valores** (lo que valida `ProjectionReconstructionTests`).
5. `GET {{baseUrl}}/admin/projection/failures` → lista vacía.

**Verifica en la base:**
| Momento | Qué debe verse |
|---|---|
| Justo después del `rebuild` | `projection_checkpoints` en 0 (o sin filas) y `rm_loan_summaries`, `rm_payment_history`, etc. **vacías**; `stored_events` y `event_streams` **intactos** (mismo conteo que antes). |
| Durante el replay | `select count(*) from rm_loan_summaries` va subiendo; los jobs siguen respondiendo 200. |
| Al terminar | Q6: `last_sequence = max_sequence` en todos los proyectores. Q3 y Q4 **idénticos** a lo anotado en el paso 1 (incluyendo `payment_date` = fecha contable y `last_payment_at`). |
| Fallos | `select * from projection_failures` → 0 filas. |

## Flujo C: crédito revolvente

Los jobs revolventes no se han medido ni ejercitado con datos reales; este flujo los cubre, con fechas contables.

1. `POST {{baseUrl}}/revolving-credits`
```json
{ "externalCustomerId": "{{customerId}}", "creditLimit": 500000, "currency": "CRC",
  "interestRate": 24, "minimumPaymentPercentage": 5, "billingCycleDay": 15, "gracePeriodDays": 5 }
```
   Guarda el id como `creditId`.

   **Verifica:** `event_streams` una fila `RevolvingCredit`; Q1 con `<creditId>` → v1 `CreditLineCreated`. Q10 (~6 s): `status = Pending`, `credit_limit = 500000`, `current_balance = 0`, `available_credit = 500000`.
2. `POST /revolving-credits/{{creditId}}/activate`

   **Verifica:** Q1 → `CreditLineActivated` (`fecha_contable` = fecha actual). Q10: `status = Active`, `activated_at` = fecha contable, `next_statement_date` definida.
3. `POST /revolving-credits/{{creditId}}/draw` → `{ "amount": 100000, "currency": "CRC", "description": "Compra de prueba" }`

   **Verifica:** Q1 → `FundsDrawn`. Q10: `current_balance = 100000`, `available_credit = 400000`; la segunda consulta muestra una transacción `Draw` con `balance_after = 100000`.
4. **Devengo:** `POST {{baseUrl}}/admin/revolving-credits/{{creditId}}/accrue-interest`
   - Con la fecha contable del día de la activación: `skipped: true` (sin evento nuevo en Q1).
   - Avanza la fecha 1 día y repite: `skipped: false`, interés de 1 día → Q1: `RevolvingInterestAccrued`; Q10: `accrued_interest` > 0 y `last_interest_accrual_date` = nueva fecha.
   - Repetir el mismo día: `skipped: true` (sin evento nuevo).
5. **Estado de cuenta:** avanza la fecha contable hasta pasar el día de corte (15) y llama `POST {{baseUrl}}/admin/revolving-credits/{{creditId}}/generate-statement` (usa la fecha contable como fecha del estado). Esperado: 200 con `StatementDate` = fecha contable, `NewBalance` y `MinimumPayment`.

   **Verifica:** Q1 → `StatementGenerated`. Q10 (tercera consulta): una fila con `statement_date` = fecha contable, `previous_balance = 0`, `purchases = 100000`, `interest_charged` = el interés devengado, `new_balance` = suma, `minimum_payment` ≈ 5 % del saldo, `is_paid = false`; en el resumen, `last_statement_date`, `payment_due_date` y `current_minimum_payment` actualizados.
6. **Pago:** `POST /revolving-credits/{{creditId}}/payments` → `{ "amount": 20000, "currency": "CRC", "paymentMethod": "ACH" }`. La fecha del pago es la fecha contable.

   **Verifica:** Q1 → `RevolvingPaymentApplied`; si el pago cubre el mínimo, también `RevolvingStatementSettled` (el estado queda `is_paid = true`). Q10: `current_balance` bajó 20000 (primero a interés y comisiones); transacción `Payment` con `transaction_date` = fecha contable.
7. Tras ~6 s: `GET /revolving-credits/{{creditId}}`, `/transactions`, `/statements` deben coincidir con las consultas Q10.
8. **Mora:** sin pagar el mínimo del siguiente estado, avanza la fecha pasada su vencimiento más la gracia y corre `POST /admin/jobs/revolving-payment-missed`. Esperado: 200; el estado vencido se registra una sola vez aunque repitas el job el mismo día contable.

   **Verifica:** Q1 → un `RevolvingPaymentMissed`; Q10: `consecutive_missed_payments = 1`. Repetir el job: **sin evento nuevo**.
9. **Jobs:** `POST /admin/jobs/revolving-interest-accrual`, `/statement-generation`, `/revolving-payment-missed`. Esperado: 200 y sin duplicar estado de cuenta ni devengo en la misma fecha contable (Q1 sin eventos repetidos para la misma `fecha_contable`).
10. `GET /loans/customer/{{customerId}}` **no** debe mostrar la línea revolvente como préstamo (equivale a `Catalog_DoesNotReturnLoansForRevolvingType`).

    **Verifica:** `rm_loan_summaries` no tiene fila con el id de la línea; `event_streams` la tiene con `stream_type = 'RevolvingCredit'`.

> No se ha verificado aún si `activate` sigue el mismo patrón de confirmación que el desembolso del préstamo: anótalo en el registro si aparece.

## Flujo D: regla de préstamos activos

- Repite A1 + A2 (con confirmación) varias veces con el mismo `customerId`.
- Esperado: al superar el máximo de la política `default`, A1 rechaza con el motivo de `ActiveLoansRule`.
- Solo cuentan como activos los desembolsados/confirmados.
- Se liberan con `POST /loans/{id}/payoff` (`{ "paymentMethod": "ACH" }`).

**Verifica en la base:**
| Tabla | Qué debe verse |
|---|---|
| `event_streams` | Un stream `LoanContract` por cada préstamo creado; **el rechazado no crea stream** (el conteo no sube). |
| `stored_events` | Solo los préstamos aprobados tienen `ContractCreated`; la regla decide con los eventos, no con `rm_*`. |
| `payoff` | Tras `payoff`: evento `PaymentApplied` + `ContractPaidOff`; `rm_loan_summaries.status = PaidOff`, `current_balance = 0`; `rm_pending_disbursements` sin fila; al crear otro préstamo ya no se rechaza. |

## Qué reportar si algo falla

Endpoint, código HTTP, cuerpo de la respuesta **y el resultado de Q1/Q2/Q6** del préstamo afectado. Casos más sensibles: Flujo B (jobs durante el rebuild y valores iguales después), C9 (jobs revolventes sin duplicar) y C10 (la revolvente no se cuela como préstamo).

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
