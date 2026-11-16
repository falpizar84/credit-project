## ADDED Requirements

### Requirement: La fecha contable es un stream de eventos
El sistema SHALL mantener la fecha contable vigente como el estado de un aggregate `BusinessDay` event-sourced, identificado por una clave de ámbito (`default` por ahora). El stream MUST ser la única fuente de verdad: ninguna decisión de negocio SHALL depender de una tabla o proyección de la fecha.

#### Scenario: Apertura inicial
- **WHEN** se consulta la fecha contable y el ámbito no tiene stream
- **THEN** el sistema registra `BusinessDayOpened` con la fecha del reloj real en UTC y devuelve esa fecha
- **AND** una apertura concurrente no crea un segundo stream ni un segundo evento de apertura

#### Scenario: Consulta de la fecha vigente
- **WHEN** el stream tiene eventos
- **THEN** la fecha vigente es la `NewDate` del último `BusinessDateAdvanced`, o la fecha de apertura si no hay avances

### Requirement: La fecha contable solo avanza hacia adelante
El sistema SHALL permitir avanzar la fecha contable únicamente a una fecha estrictamente posterior a la vigente. Cada avance MUST registrar `BusinessDateAdvanced` con la fecha anterior, la nueva, quién lo hizo, el motivo y el instante real.

#### Scenario: Avance válido
- **WHEN** se solicita avanzar de 2026-11-16 a 2026-11-17 con un motivo
- **THEN** se registra `BusinessDateAdvanced` y la fecha vigente pasa a 2026-11-17

#### Scenario: Retroceso o misma fecha rechazados
- **WHEN** se solicita una fecha igual o anterior a la vigente
- **THEN** el comando falla con un error de dominio y no se registra ningún evento

#### Scenario: Avance sin motivo
- **WHEN** se solicita avanzar sin motivo
- **THEN** el comando es rechazado por validación

#### Scenario: Avances concurrentes
- **WHEN** dos avances se envían a la vez sobre la misma versión del stream
- **THEN** solo uno se persiste y el otro falla por concurrencia optimista

### Requirement: Los jobs y comandos de negocio usan la fecha contable
Los jobs de devengo, mora, clasificación de riesgo, ajuste de tasa y estados de cuenta, y los handlers de desembolso, pago y reclasificación, SHALL obtener la fecha de negocio de `IBusinessDateProvider` y no del reloj del sistema. Los endpoints manuales `accrue-interest` (préstamo y revolvente) MUST usar la misma fecha.

#### Scenario: Devengo sigue la fecha contable
- **WHEN** un préstamo activo fue desembolsado el 2026-11-16 y la fecha contable avanza al 2026-11-17
- **THEN** el devengo calcula el periodo 2026-11-16 → 2026-11-17 e interés de un día, sin importar el reloj real

#### Scenario: Misma fecha no devenga
- **WHEN** el devengo corre y la fecha contable es igual a la del último devengo
- **THEN** no se emite ningún evento y la respuesta indica que se omitió

#### Scenario: Idempotencia por fecha
- **WHEN** el mismo job corre dos veces con la misma fecha contable
- **THEN** la segunda ejecución no emite eventos duplicados

### Requirement: Los eventos transportan la fecha contable
Los eventos de préstamo y revolvente con efecto de negocio dependiente del tiempo SHALL incluir `BusinessDate`. Los eventos ya persistidos sin ese campo MUST seguir siendo válidos, usando la fecha de `OccurredAt` como respaldo. `ApplyEvent` SHALL NOT leer el reloj del sistema.

#### Scenario: Evento nuevo con fecha contable
- **WHEN** se aplica un pago con fecha contable 2026-11-20
- **THEN** el evento `PaymentApplied` guarda `BusinessDate` 2026-11-20 y `OccurredAt` con el instante real

#### Scenario: Evento histórico sin fecha contable
- **WHEN** se rehidrata un stream con eventos anteriores a este cambio
- **THEN** el estado se reconstruye igual que antes, usando la fecha de `OccurredAt`

#### Scenario: Reconstrucción determinista
- **WHEN** se reconstruyen las proyecciones desde cero
- **THEN** las columnas de negocio resultan idénticas a las mantenidas, derivadas de `BusinessDate` o `OccurredAt` y nunca del reloj

### Requirement: Modo de avance configurable
El sistema SHALL ofrecer un modo configurable de avance de la fecha contable: `Manual` (solo por el endpoint administrativo) y `FollowSystemClock` (un worker avanza la fecha cuando el reloj real cruza la hora de corte configurada). `FollowSystemClock` MUST ser transitorio y se retirará cuando el cierre diario orqueste el avance.

#### Scenario: Modo manual
- **WHEN** el modo es `Manual` y pasa la hora de corte
- **THEN** la fecha contable no cambia hasta que un administrador la avance

#### Scenario: Modo que sigue el reloj
- **WHEN** el modo es `FollowSystemClock` y el reloj real supera la fecha vigente tras la hora de corte
- **THEN** el worker registra `BusinessDateAdvanced` con actor `system` hasta alcanzar la fecha del reloj, un día por evento

#### Scenario: Worker tras una caída
- **WHEN** el servicio estuvo apagado varios días en modo `FollowSystemClock`
- **THEN** al arrancar avanza día por día, de modo que el devengo cubre cada día sin saltos

### Requirement: API de administración de la fecha contable
El sistema SHALL exponer la consulta de la fecha contable vigente y su avance controlado.

#### Scenario: Consultar la fecha
- **WHEN** se llama `GET /api/v1/admin/business-date`
- **THEN** responde 200 con la fecha vigente, el modo de avance y el último avance (quién, cuándo, motivo)

#### Scenario: Avanzar la fecha
- **WHEN** se llama `POST /api/v1/admin/business-date/advance` con una fecha futura y un motivo
- **THEN** responde 200 con la nueva fecha

#### Scenario: Avance inválido
- **WHEN** la fecha no es posterior a la vigente
- **THEN** responde 400 con el motivo

### Requirement: Conformidad con D-08 y D-00
El código de negocio SHALL NOT inyectar `TimeProvider` ni leer `DateTime.UtcNow`/`DateTimeOffset.UtcNow` para decidir. Un test de arquitectura MUST verificarlo para jobs, handlers de comandos de negocio y agregados; las marcas técnicas quedan en una lista de excepciones explícita.

#### Scenario: Un job usa el reloj del sistema
- **WHEN** un job de negocio depende de `TimeProvider` o `DateTime.UtcNow`
- **THEN** el test de conformidad falla indicando el tipo
