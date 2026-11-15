## ADDED Requirements

### Requirement: La clasificación de riesgo es una decisión del aggregate
El sistema SHALL calcular la categoría de riesgo y la estimación de provisión dentro de `LoanContractAggregate`, a partir de su estado reconstruido y de la fecha de evaluación recibida como parámetro (días de mora = `max(0, fecha de evaluación - próxima fecha de pago)`). El estado del aggregate SHALL conservar la categoría y la estimación vigentes, actualizadas únicamente al aplicar el evento `LoanRiskCategoryChanged`.

#### Scenario: Cambio de categoría emite evento en el stream
- **WHEN** el aggregate recibe la orden de clasificar con una fecha de evaluación 32 días posterior a su próximo pago y su categoría vigente es A2
- **THEN** emite `LoanRiskCategoryChanged` con `PreviousCategory = A2` y `NewCategory = B1`
- **THEN** su estado queda con categoría B1 y la estimación recalculada

#### Scenario: Sin cambio no emite evento
- **WHEN** el aggregate recibe la orden de clasificar y la categoría calculada coincide con la vigente
- **THEN** no emite ningún evento

#### Scenario: Primera clasificación
- **WHEN** el aggregate no tiene categoría vigente y recibe la orden de clasificar
- **THEN** emite `LoanRiskCategoryChanged` con `PreviousCategory = null`

#### Scenario: Rehidratación desde un snapshot anterior
- **WHEN** se rehidrata un aggregate desde un snapshot guardado antes de existir la categoría de riesgo
- **THEN** el estado se carga con categoría y estimación nulas y los eventos posteriores completan el estado

---

### Requirement: El read model de riesgo se actualiza solo por proyección
El sistema SHALL actualizar `risk_category` y `estimated_provision` en `rm_loan_summaries` únicamente mediante un proyector que procese `LoanRiskCategoryChanged`. El proceso de clasificación SHALL NOT escribir directamente en `rm_loan_summaries`.

#### Scenario: Proyector refleja el evento
- **WHEN** el despachador procesa un `LoanRiskCategoryChanged` con `NewCategory = B1` y `EstimatedProvision = 500`
- **THEN** `rm_loan_summaries` queda con `risk_category = 'B1'` y `estimated_provision = 500` para ese préstamo

#### Scenario: Reproceso idempotente
- **WHEN** el mismo `LoanRiskCategoryChanged` se procesa dos veces
- **THEN** `rm_loan_summaries` queda igual que tras la primera vez

#### Scenario: Reconstrucción conserva la categoría
- **WHEN** se vacían las proyecciones y se reconstruyen desde los eventos
- **THEN** cada préstamo recupera la categoría y la provisión de su último `LoanRiskCategoryChanged`

---

### Requirement: La reclasificación manual la decide el aggregate
El sistema SHALL resolver la reclasificación manual por analista dentro de `LoanContractAggregate`, usando su estado reconstruido (categoría vigente y saldo actual). El aggregate SHALL rechazar una categoría menos riesgosa que la vigente y, cuando acepte un cambio, SHALL emitir `LoanRiskCategoryChanged` con `IsManual = true`. El endpoint SHALL delegar en un comando de Aplicación y SHALL NOT consultar `rm_loan_summaries` ni escribir en él.

#### Scenario: Degradación manual emite evento manual
- **WHEN** el aggregate tiene categoría A2 y el analista pide B1
- **THEN** emite `LoanRiskCategoryChanged` con `NewCategory = B1` e `IsManual = true`
- **THEN** la estimación se calcula con el saldo del aggregate

#### Scenario: Mejora manual rechazada
- **WHEN** el aggregate tiene categoría C1 y el analista pide A2
- **THEN** el aggregate rechaza la operación y el endpoint responde 422 sin emitir eventos

#### Scenario: Misma categoría no emite evento
- **WHEN** el analista pide la categoría que el aggregate ya tiene
- **THEN** no se emite evento y el endpoint responde 204

#### Scenario: Proyección atrasada no altera la decisión
- **WHEN** `rm_loan_summaries` tiene una categoría distinta de la del aggregate
- **THEN** la regla de degradación se evalúa contra la categoría del aggregate

## MODIFIED Requirements

### Requirement: Clasificación automática diaria
El sistema SHALL reclasificar automáticamente cada noche todos los contratos de préstamo cuyo aggregate esté en estado `Active`, `Delinquent` o `Default`. El job SHALL enumerar los contratos desde `event_streams`, y el aggregate SHALL decidir si le aplica la clasificación según su estado reconstruido. Los días de mora SHALL calcularse a partir de los datos del propio aggregate, no de una consulta a `rm_loan_summaries`.

Si la categoría cambia respecto a la del estado del aggregate, el aggregate SHALL emitir el evento `LoanRiskCategoryChanged`.

#### Scenario: Reclasificación detecta cambio de categoría
- **WHEN** el job corre y un préstamo tiene 32 días de mora (categoría B1) pero su estado tenía A2
- **THEN** el aggregate emite `LoanRiskCategoryChanged` con la categoría B1 y la estimación recalculada

#### Scenario: Sin cambio no emite evento
- **WHEN** el job corre y la categoría calculada coincide con la del estado del aggregate
- **THEN** no se emite `LoanRiskCategoryChanged`

#### Scenario: Préstamos pagados o aprobados sin desembolsar no se reclasifican
- **WHEN** el job corre sobre contratos cuyo aggregate está en `PaidOff` o `Approved`
- **THEN** el aggregate ignora la clasificación y no emite eventos

#### Scenario: Préstamo con proyección atrasada se clasifica igual
- **WHEN** un préstamo activo aún no aparece en `rm_loan_summaries` porque su evento de creación no se proyectó
- **THEN** el job lo incluye en la corrida y el aggregate lo clasifica
