## ADDED Requirements

### Requirement: Estado por cuota
El sistema SHALL llevar, para cada cuota del plan de pagos, su estado (`Pending`, `Partial`, `Paid`, `PastDue`) y los montos pagados y pendientes de cada componente: interés, capital, interés moratorio y cargo por mora. El estado de las cuotas MUST derivarse solo de los eventos del préstamo (D-00) y fecharse con la fecha contable (D-08).

#### Scenario: Cuota recién generada
- **WHEN** se confirma el desembolso
- **THEN** todas las cuotas del plan quedan en `Pending`, con lo pendiente igual al interés y capital del plan, sin nada pagado

#### Scenario: Rehidratación de eventos históricos
- **WHEN** se rehidrata un préstamo cuyos `PaymentApplied` no traen la asignación por cuota
- **THEN** cada pago histórico se asigna completo a la cuota `PaymentNumber` que indica el evento, como lo hacía el comportamiento anterior, sin error

### Requirement: Pago parcial antes del vencimiento
El sistema SHALL abonar un pago, mientras la cuota en curso no esté vencida, a lo pendiente de esa cuota según la prelación del producto. La cuota MUST quedar `Partial` mientras falte algún monto y `Paid` solo cuando se cubra completa. Lo que exceda lo pendiente de la cuota en curso SHALL ir a capital.

#### Scenario: Dos pagos de 5,000 cubren una cuota de 10,000
- **WHEN** la cuota en curso es de 10,000, no ha vencido y se aplican dos pagos de 5,000
- **THEN** después del primero la cuota está `Partial` con 5,000 pendiente
- **AND** después del segundo la cuota está `Paid` y la próxima cuota pasa a ser la siguiente del plan

#### Scenario: Pago mayor que la cuota estando al día
- **WHEN** la cuota en curso tiene 10,000 pendiente y se paga 15,000 sin cuotas vencidas
- **THEN** la cuota queda `Paid` y los 5,000 restantes reducen el capital del préstamo

### Requirement: Cuota vencida y entrada en mora
El sistema SHALL marcar como `PastDue` una cuota que llega al día contable siguiente a su vencimiento sin estar cubierta completa, sea por impago o por pago parcial, y poner el préstamo en `PastDue`. El proceso diario de mora MUST hacerlo una sola vez por cuota y ser idempotente por fecha contable.

#### Scenario: Cuota sin pagar vence
- **WHEN** la fecha contable pasa al día siguiente del vencimiento y la cuota no tiene pagos
- **THEN** se registra la cuota como vencida y el préstamo queda en `PastDue`

#### Scenario: Cuota con pago parcial vence
- **WHEN** la cuota tiene 6,000 pagados de 10,000 y vence
- **THEN** la cuota queda `PastDue` con 4,000 pendiente y el préstamo queda en `PastDue`

#### Scenario: Mora de una cuota posterior tras haber salido de mora
- **WHEN** la cuota 1 estuvo vencida y se pagó completa, y la cuota 2 vence sin cubrirse
- **THEN** la cuota 2 queda `PastDue` y el préstamo vuelve a `PastDue`

#### Scenario: Proceso repetido el mismo día contable
- **WHEN** el proceso diario de mora corre dos veces con la misma fecha contable
- **THEN** la segunda corrida no registra ningún evento

### Requirement: Cargos por mora desde el fin de la gracia
El sistema SHALL aplicar los cargos por mora configurados en el producto únicamente después de vencido el periodo de gracia (`GracePeriodDays`), sin cobro retroactivo de los días de gracia. La configuración MUST permitir: ningún cargo, solo interés moratorio, solo cargo por mora, o ambos.
- **Interés moratorio:** se devenga cada día contable de mora posterior a la gracia, sobre el capital vencido pendiente de cada cuota `PastDue`, a la tasa moratoria del producto.
- **Cargo por mora:** un monto fijo, una sola vez por cuota vencida, al terminar la gracia.

#### Scenario: Pago dentro de la gracia
- **WHEN** la cuota vence, la gracia es de 5 días y el cliente paga todo lo pendiente el día 3
- **THEN** no se devenga interés moratorio ni se aplica cargo por mora, y el préstamo vuelve a `Active`

#### Scenario: Interés moratorio diario después de la gracia
- **WHEN** la cuota tiene 8,000 de capital vencido, la gracia es de 5 días y la fecha contable avanza al día 7 de atraso
- **THEN** se devenga interés moratorio por los días 6 y 7 sobre 8,000, y ninguno por los días 1 a 5

#### Scenario: Cargo por mora único por cuota
- **WHEN** termina la gracia de una cuota vencida y el producto tiene cargo por mora
- **THEN** se aplica el cargo fijo una vez a esa cuota, y no se vuelve a aplicar en los días siguientes

#### Scenario: Producto sin cargos por mora
- **WHEN** el producto no tiene interés moratorio ni cargo por mora
- **THEN** la cuota vencida mantiene el préstamo en `PastDue`, pero no se le suman cargos

#### Scenario: Interés moratorio deja de correr al pagar el capital vencido
- **WHEN** se paga todo el capital vencido de una cuota
- **THEN** a partir de esa fecha contable no se devenga más interés moratorio sobre esa cuota

### Requirement: Prelación por cuota en mora
El sistema SHALL aplicar un pago a un préstamo con cuotas vencidas cuota por cuota, empezando por la más antigua. Dentro de cada cuota se sigue la prelación configurada del producto (`PaymentWaterfall`, por defecto: cargos → interés moratorio → interés → capital). Lo que sobre después de cubrir todas las cuotas vencidas y sus cargos SHALL ir a capital.

#### Scenario: Pago cubre la mora más antigua primero
- **WHEN** las cuotas 3 y 4 están vencidas y el pago alcanza solo para la 3 con sus cargos
- **THEN** la cuota 3 queda `Paid` y la 4 sigue `PastDue` sin abono

#### Scenario: Cargos antes que la cuota
- **WHEN** una cuota vencida tiene 150 de cargo por mora, 40 de interés moratorio y 10,000 de cuota, y se pagan 190
- **THEN** se cubren el cargo y el interés moratorio y la cuota sigue con 10,000 pendiente

#### Scenario: Sobrante después de cubrir la mora
- **WHEN** el pago cubre todas las cuotas vencidas y sus cargos y sobran 3,000
- **THEN** los 3,000 reducen el capital del préstamo

### Requirement: Salida de mora
El sistema SHALL devolver el préstamo a `Active` cuando, tras un pago, no quedan cuotas `PastDue` ni cargos por mora pendientes. Un pago que deja cualquier monto vencido pendiente MUST mantenerlo en `PastDue`. No existe un estado intermedio.

#### Scenario: Pago de todo lo adeudado
- **WHEN** un préstamo `PastDue` paga toda la cuota vencida y sus cargos
- **THEN** el préstamo queda `Active` y se registra la fecha contable de salida de mora en el historial

#### Scenario: Pago parcial estando en mora
- **WHEN** un préstamo `PastDue` paga menos de lo vencido
- **THEN** el préstamo sigue en `PastDue`

### Requirement: Antigüedad de mora diaria
El sistema SHALL calcular los días de atraso del préstamo, para cada fecha contable, desde el vencimiento de la cuota impaga más antigua cuya fecha ya pasó (esté o no registrada aún como `PastDue`), o 0 si no hay. La clasificación de riesgo y el default automático MUST usar esos días.

#### Scenario: Días de atraso con un pago que no cubre la cuota más antigua
- **WHEN** la cuota 3 venció hace 20 días y se hizo un pago parcial que no la cubre
- **THEN** los días de atraso siguen siendo 20

#### Scenario: Sin cuotas vencidas
- **WHEN** todas las cuotas exigibles están pagadas
- **THEN** los días de atraso son 0

### Requirement: Historial de atrasos separado del estado
El sistema SHALL conservar, a partir de los eventos, el historial de atrasos del préstamo sin que influya en el estado operativo: total de cuotas vencidas, máximo de días de atraso alcanzado, fecha contable del último atraso y fecha contable de la última salida de mora.

#### Scenario: Historial tras pagar la mora
- **WHEN** un préstamo cae en mora con 10 días de atraso y la paga
- **THEN** queda `Active` con total de cuotas vencidas = 1, máximo de días de atraso = 10 y la fecha de salida de mora registrada

### Requirement: Estados de contrato como conjunto cerrado
El sistema SHALL representar los estados del contrato con un conjunto cerrado definido en el dominio, con `PastDue` en lugar de `Delinquent`. Las tablas `rm_*` MUST rechazar valores de `status` fuera del conjunto. Los eventos históricos con `"Delinquent"` SHALL leerse como `PastDue`.

#### Scenario: Evento histórico con Delinquent
- **WHEN** se deserializa un evento cuyo estado dice `"Delinquent"`
- **THEN** el valor se interpreta como `PastDue`

#### Scenario: Valor desconocido rechazado en la proyección
- **WHEN** se intenta escribir en `rm_loan_summaries` un `status` fuera del conjunto
- **THEN** la base de datos rechaza la escritura

### Requirement: Cuota fija al día con interés devengado
El sistema SHALL calcular la cuota de un préstamo al día como cuota fija: el interés exigible MUST ser el devengado hasta el vencimiento y el capital, la diferencia entre la cuota y ese interés. Una cuota vencida SHALL conservar el interés y el capital fijados a su vencimiento, más sus cargos por mora.

#### Scenario: Pago puntual
- **WHEN** la cuota fija es 10,000 y el interés devengado al vencimiento es 1,800
- **THEN** la cuota exige 1,800 de interés y 8,200 de capital

#### Scenario: Cuota vencida conserva sus montos
- **WHEN** la cuota vence con 1,800 de interés y 8,200 de capital sin pagar
- **THEN** sigue exigiendo 1,800 y 8,200 más los cargos por mora que correspondan

### Requirement: Recálculo del plan tras abono a capital
El sistema SHALL recalcular el plan de pagos en el mismo pago que abona a capital, según la modalidad del préstamo: `ReduceTerm` (por defecto) mantiene la cuota y elimina las últimas cuotas; `ReduceInstallment` mantiene el plazo y baja la cuota. La modalidad MUST fijarse al crear el préstamo y poder cambiarse a solicitud del cliente.

#### Scenario: Reducir plazo por defecto
- **WHEN** un préstamo sin modalidad indicada recibe un abono a capital
- **THEN** el plan conserva el monto de la cuota y tiene menos cuotas

#### Scenario: Reducir cuota
- **WHEN** el préstamo tiene `ReduceInstallment` y recibe un abono a capital
- **THEN** el plan conserva el número de cuotas restantes y la cuota baja

#### Scenario: Cambio de modalidad
- **WHEN** el cliente cambia la modalidad a `ReduceInstallment`
- **THEN** se registra `PrepaymentRecalculationChanged` y los abonos siguientes usan la nueva modalidad
