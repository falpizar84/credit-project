## ADDED Requirements

### Requirement: Las decisiones con efecto económico las toma el aggregate
El sistema SHALL tomar toda decisión con efecto económico (devengar intereses, registrar una cuota vencida, ajustar una tasa variable, generar un estado de cuenta, clasificar el riesgo) en el aggregate reconstruido desde su stream (snapshot más eventos posteriores). Ningún job, handler ni servicio de aplicación SHALL usar una proyección (`rm_*`) para decidir si una operación procede ni para calcular sus datos de entrada económicos.

#### Scenario: Proyección vacía no cambia la decisión
- **WHEN** se vacían todas las tablas `rm_*` y se ejecuta un job financiero
- **THEN** el job produce los mismos eventos que habría producido con las proyecciones pobladas

#### Scenario: Proyección atrasada no omite contratos
- **WHEN** existe un préstamo activo cuyo evento de creación aún no se proyectó a `rm_loan_summaries`
- **THEN** el job de devengo lo incluye en su corrida y el aggregate decide si devenga

---

### Requirement: Los contratos se enumeran desde el event store
El sistema SHALL enumerar los contratos que procesan los jobs batch desde `event_streams` por `stream_type`, sin filtrar por estado ni por ningún dato derivado. Cada aggregate SHALL decidir si la operación le aplica según su estado reconstruido.

#### Scenario: Enumeración por tipo de stream
- **WHEN** un job de préstamos pide los contratos al catálogo de streams
- **THEN** recibe los identificadores de todos los streams con `stream_type = 'LoanContract'`, incluidos los de préstamos ya pagados

#### Scenario: Enumeración paginada
- **WHEN** el catálogo contiene más streams que el tamaño de página
- **THEN** el job los recibe en páginas sucesivas por cursor, sin repetir ni omitir ningún stream

#### Scenario: Aggregate ignora la operación que no le aplica
- **WHEN** el job envía una operación batch a un aggregate cuyo estado no la admite (por ejemplo, devengo sobre un préstamo `PaidOff`)
- **THEN** el aggregate la ignora sin emitir eventos ni lanzar excepción
- **THEN** el job cuenta el contrato como omitido

---

### Requirement: Las proyecciones son prescindibles
El sistema SHALL poder borrar todas las proyecciones y reconstruirlas desde el event store sin que cambie el resultado de ningún comando. Ninguna tabla `rm_*` SHALL recibir escrituras fuera de un proyector.

#### Scenario: Reconstrucción completa
- **WHEN** se vacían las tablas `rm_*` y los checkpoints y el despachador reprocesa todos los eventos
- **THEN** las proyecciones quedan con el mismo contenido que tenían antes de vaciarlas

#### Scenario: Escritura directa a un read model
- **WHEN** una prueba de arquitectura inspecciona el código de aplicación e infraestructura
- **THEN** no existe ninguna sentencia de escritura sobre una tabla `rm_*` fuera de las clases proyector

---

### Requirement: Conformidad verificada automáticamente
El sistema SHALL incluir pruebas automáticas que fallen si un job, un handler de comando o un servicio de aplicación depende de una interfaz de consulta de lectura (`ILoanQueryService`, `IRevolvingCreditQueryService`) para decidir una operación económica.

#### Scenario: Job que depende de una consulta de lectura
- **WHEN** un job financiero recibe `ILoanQueryService` en su constructor
- **THEN** la prueba de arquitectura falla indicando el tipo infractor

#### Scenario: Consultas de la API permitidas
- **WHEN** un handler de consulta (no de comando) usa `ILoanQueryService`
- **THEN** la prueba de arquitectura no lo considera una infracción

---

### Requirement: Excepciones transitorias explícitas y verificadas
El sistema SHALL registrar cada excepción vigente a la conformidad con D-00 en una lista explícita dentro de las pruebas de arquitectura, indicando el cambio que la elimina. Una excepción que ya no corresponda a una violación real SHALL hacer fallar la prueba para forzar su retiro. Una violación nueva que no esté en la lista SHALL hacer fallar la prueba.

#### Scenario: Violación nueva no registrada
- **WHEN** se agrega un job o handler de comando que decide con `ILoanQueryService`, o un código que escribe en una tabla `rm_*` fuera de un proyector, y no figura en las excepciones
- **THEN** la prueba de arquitectura falla

#### Scenario: Excepción ya corregida
- **WHEN** una excepción registrada deja de ser una violación (por ejemplo, el job ya no usa la consulta)
- **THEN** la prueba de arquitectura falla pidiendo retirar la excepción de la lista

