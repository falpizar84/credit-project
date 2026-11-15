## ADDED Requirements

### Requirement: Posición segura de lectura sin saltar eventos
El sistema SHALL procesar eventos solo hasta una posición segura del log: aquella por debajo de la cual todas las transacciones que escriben en `stored_events` ya terminaron (confirmadas o revertidas). El despachador SHALL NOT avanzar el checkpoint de un proyector más allá de un evento mientras pueda existir una transacción en curso que vaya a confirmar un evento de `sequence` menor.

#### Scenario: Transacción en curso con sequence menor
- **WHEN** la transacción A insertó un evento con `sequence = 100` y aún no confirma, y la transacción B confirmó otro con `sequence = 101`
- **THEN** el despachador no procesa el evento 101 mientras A siga abierta
- **THEN** cuando A confirma, el despachador procesa 100 y luego 101, en orden

#### Scenario: Transacción revertida deja hueco permanente
- **WHEN** la transacción A insertó `sequence = 100` y se revirtió, y existen eventos confirmados con `sequence` 99 y 101
- **THEN** el despachador procesa 99 y 101 una vez que ninguna transacción de escritura sigue abierta
- **THEN** el hueco en 100 no se trata como evento perdido ni como fallo

#### Scenario: Sin transacciones abiertas
- **WHEN** no hay transacciones de escritura en curso sobre `stored_events`
- **THEN** el despachador procesa todos los eventos confirmados disponibles sin esperar

#### Scenario: Retraso prolongado
- **WHEN** una transacción de escritura permanece abierta más tiempo que el umbral configurado
- **THEN** el despachador registra una advertencia indicando el retraso y la posición bloqueada
- **THEN** el despachador no avanza el checkpoint más allá de esa posición

---

### Requirement: Fallo de proyección distinto de hueco de secuencia
El sistema SHALL distinguir entre un evento que no se pudo proyectar (fallo, registrado en `projection_failures`) y un evento que aún no es visible (hueco de `sequence`). Un evento cuya transacción aún no terminó SHALL NOT registrarse como fallo ni consumir reintentos.

#### Scenario: Evento aún no visible
- **WHEN** el despachador consulta eventos y existe un hueco por una transacción abierta
- **THEN** no se escribe nada en `projection_failures` y no se ejecuta la política de reintentos

#### Scenario: Evento visible que falla
- **WHEN** un evento ya confirmado falla en su proyector tras los reintentos
- **THEN** se registra en `projection_failures` y el checkpoint avanza, como ya especifica la política de reintentos
