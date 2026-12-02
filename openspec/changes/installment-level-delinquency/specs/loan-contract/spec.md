## RENAMED Requirements

- FROM: `### Requirement: Registro de pago perdido y transición a Delinquent`
- TO: `### Requirement: Registro de cuota vencida y transición a PastDue`

## MODIFIED Requirements

### Requirement: Aplicación de pagos
El sistema SHALL aplicar pagos a préstamos en estado `Active` o `PastDue` cuota por cuota: primero las cuotas vencidas, de la más antigua a la más reciente, después la cuota en curso y, con lo que sobre, el capital. Dentro de cada cuota, el monto se distribuye según la prelación configurada del producto (por defecto: **cargos → interés moratorio → interés → capital**).

Si el pago cubre completamente el saldo restante, el sistema emite automáticamente `ContractPaidOff`.

#### Scenario: Pago parcial en orden correcto
- **WHEN** se aplica un pago insuficiente para cubrir todas las deudas
- **THEN** se emite `PaymentApplied` con breakdown detallado: `FeePaid`, `PenaltyInterestPaid`, `InterestPaid`, `PrincipalPaid`, `NewBalance` y la asignación por cuota
- **THEN** el saldo se reduce en el monto de capital efectivamente pagado
- **THEN** la cuota que no se cubre completa queda `Partial` (o sigue `PastDue` si estaba vencida) y no cuenta como pagada

#### Scenario: Pago cubre saldo completo — payoff automático
- **WHEN** el pago cubre `CurrentBalance + AccruedInterest + TotalFees` completo
- **THEN** se emite `PaymentApplied` seguido automáticamente de `ContractPaidOff`
- **THEN** el contrato transita a estado `PaidOff` con `CurrentBalance = 0`

#### Scenario: Excedente a capital
- **WHEN** el pago supera lo exigible (cuotas vencidas, sus cargos y la cuota en curso)
- **THEN** el excedente reduce el capital y `PaymentApplied` lo informa por separado

#### Scenario: Moneda incorrecta rechazada
- **WHEN** el pago se realiza en moneda distinta a la del contrato
- **THEN** el sistema lanza `DomainException` indicando la moneda esperada

#### Scenario: Pago en contrato no pagable rechazado
- **WHEN** el contrato está en estado `Default` o `PaidOff`
- **THEN** el sistema lanza `DomainException` indicando que el contrato no está en estado pagable

### Requirement: Acumulación de interés diario
El sistema SHALL acumular interés corriente sobre el saldo de capital pendiente de préstamos `Active` y `PastDue` de forma periódica mediante un worker en background, una vez por fecha contable.

Fórmula: `interés_periodo = tasa_diaria(balance) × días_del_periodo`

El interés acumulado se suma a `AccruedInterest`; no reduce el `CurrentBalance`. El interés moratorio se devenga aparte (capacidad `loan-installment-delinquency`).

#### Scenario: Acumulación exitosa en contrato activo
- **WHEN** se ejecuta el devengo sobre un contrato `Active`
- **THEN** se emite `InterestAccrued` con monto, período y saldo al momento del cálculo
- **THEN** `AccruedInterest` se incrementa en el monto calculado

#### Scenario: Acumulación en contrato en mora
- **WHEN** se ejecuta el devengo sobre un contrato `PastDue`
- **THEN** se emite `InterestAccrued` igual que en un contrato `Active`

#### Scenario: Acumulación rechazada en estado incorrecto
- **WHEN** se intenta acumular interés en un contrato que no está en estado `Active` ni `PastDue`
- **THEN** el sistema lanza `DomainException`

### Requirement: Registro de cuota vencida y transición a PastDue
El sistema SHALL registrar como vencida, en préstamos `Active` o `PastDue`, cada cuota que llega al día contable siguiente a su vencimiento sin estar cubierta completa, y transitar el contrato a `PastDue`. El registro de la cuota vencida no aplica cargos: los cargos por mora se aplican al terminar la gracia (capacidad `loan-installment-delinquency`).

#### Scenario: Primera cuota vencida — transición a PastDue
- **WHEN** se registra una cuota vencida en un contrato `Active`
- **THEN** se emite `PaymentMissed` con número de cuota, fecha de vencimiento, monto pendiente y días de atraso
- **THEN** el contrato transita a estado `PastDue`

#### Scenario: Cuota no registrada dos veces
- **WHEN** se intenta registrar como vencida una cuota que ya está `PastDue`
- **THEN** el sistema no emite un evento nuevo

#### Scenario: Cuota pagada no se registra como vencida
- **WHEN** la cuota está `Paid` al llegar su vencimiento
- **THEN** no se registra como vencida

#### Scenario: Cuota no existente en schedule
- **WHEN** se registra como vencido un número de cuota que no existe en el schedule
- **THEN** el sistema lanza `DomainException`

### Requirement: Auto-default por mora extendida
El sistema SHALL marcar automáticamente un contrato como `Default` cuando, en el proceso diario de mora, los días de atraso desde la cuota vencida más antigua alcanzan el umbral de la política (`AutoDefaultThresholdDays`, por defecto **90**).

#### Scenario: Auto-default por antigüedad diaria
- **WHEN** el proceso diario de mora corre con una fecha contable en la que la cuota vencida más antigua cumple 90 días de atraso
- **THEN** se emite `ContractDefaulted`
- **THEN** el contrato transita a estado `Default`

#### Scenario: Default manual explícito
- **WHEN** se ejecuta `MarkAsDefault(reason)` con cualquier motivo
- **THEN** se emite `ContractDefaulted` si el contrato no está ya en `Default`
- **THEN** el contrato transita a estado `Default`

#### Scenario: Default idempotente
- **WHEN** se llama `MarkAsDefault` en un contrato ya en `Default`
- **THEN** no se emite ningún evento adicional
