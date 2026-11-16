## Context

- D-08 de `Docs/guia-core-bancario.md`: la fecha contable es del dominio, los comandos reciben `BusinessDate`, `ApplyEvent` no lee el reloj y la fecha avanza solo en el cierre diario. La hoja de ruta lo agenda como `business-day-and-eod` (Fase 1), con aggregates `BusinessDay` y `EodRun`.
- Estado actual: los siete jobs inyectan `TimeProvider` (registrado como `TimeProvider.System` en `Application/DependencyInjection.cs:40`). Los endpoints `accrue-interest` manuales (`AdminEndpoints.cs`, líneas 96 y 155) usan `DateTime.UtcNow.Date`. Hay ~30 usos de `UtcNow` en Domain y Application, mezclados: unos son fecha de negocio (desembolso, pago, devengo) y otros marcas técnicas (`OccurredAt`, auditoría).
- No hay endpoint ni mecanismo para simular fechas; probar un devengo exige esperar un día real (el corte es UTC, a las 18:00 hora de Costa Rica).
- D-00: las decisiones no pueden depender de proyecciones. Una tabla mutable de fecha sería estado fuera del event store; por eso se modela como stream.
- Restricciones: Dapper + Npgsql sin EF; el event store ya soporta cualquier `stream_type`; los eventos históricos no se migran.

## Goals / Non-Goals

**Goals:**
- Una fecha contable persistida como stream, con avance explícito, solo hacia adelante y auditable.
- Que jobs, handlers y endpoints manuales de negocio decidan con esa fecha y no con el reloj.
- Eventos con `BusinessDate` de forma retrocompatible, y reconstrucción de proyecciones determinista.
- Dejar la base lista para `EodRun` sin rehacer el modelo.
- Poder probar devengos y mora avanzando la fecha desde Postman.

**Non-Goals:**
- Orquestador `EodRun`, sus pasos y checkpoints.
- Zona horaria y hora de corte por jurisdicción (la hora de corte arranca como configuración global en UTC).
- Calendario de feriados, día hábil y fecha valor.
- Una fecha por entidad o jurisdicción (solo se deja la clave de ámbito).
- Migrar o reescribir eventos históricos.

## Decisions

### D1. Stream de eventos en vez de tabla de configuración
`BusinessDay` es un aggregate event-sourced con eventos `BusinessDayOpened(scope, date, openedAt)` y `BusinessDateAdvanced(scope, previousDate, newDate, advancedBy, reason, advancedAt)`. La fecha vigente es el estado del aggregate. Control de concurrencia optimista con la versión del stream.
- *Alternativa:* tabla `business_dates` con una fila por entidad. Más simple, pero es estado mutable fuera del event store, viola D-00 y habría que migrarla cuando llegue `EodRun`, que necesita el historial de avances.
- Una proyección de solo lectura puede añadirse luego para reportes, sin que ninguna decisión dependa de ella.

### D2. Identidad del stream por clave de ámbito
El id del stream se deriva de forma determinista de la clave de ámbito (`default`) con un UUID basado en hash (nombre fijo + ámbito), de modo que cualquier instancia lo localiza sin tabla de búsqueda. Hoy hay un solo ámbito. Cuando exista `jurisdiction-profile`, se añadirán ámbitos por entidad sin cambiar el modelo.
- *Alternativa:* un id aleatorio guardado en configuración. Se pierde en cada entorno nuevo y exige sincronizar.

### D3. `IBusinessDateProvider` lee del stream en cada llamada
`GetAsync(scope = "default")` rehidrata el aggregate (pocos eventos: uno por día) y devuelve la fecha. Sin caché en la primera versión: evita invalidación y desfases entre instancias; el costo es una lectura pequeña por job o comando. Si la medición lo exige, se añade un snapshot del aggregate (el repositorio ya soporta snapshots) y no una caché en memoria.
- Apertura perezosa: si no hay stream, se abre con la fecha UTC del reloj real mediante `AppendAsync` con versión esperada 0; la colisión concurrente se resuelve releyendo.
- *Alternativa:* inicializar solo por migración o arranque. Se descartó porque falla en entornos nuevos y en pruebas con bases desechables.

### D4. Los jobs reciben la fecha contable, no el reloj
Los jobs dejan de inyectar `TimeProvider` y piden la fecha a `IBusinessDateProvider` una vez al inicio de cada ejecución, y la usan para todos los streams de esa corrida (consistencia dentro del lote). Los agregados reciben la fecha como parámetro (`TryAccrueInterest(asOfDate)` ya lo hace). La idempotencia por (contrato, fecha contable) ya existe en los agregados para el devengo; se verifica y se completa para mora y clasificación.
- Los marcadores técnicos (reintentos, backoff, `OccurredAt`) siguen en el reloj real mediante `TimeProvider`.

### D5. `BusinessDate` aditivo en eventos, con respaldo a `OccurredAt`
Los eventos con efecto de negocio dependiente del tiempo reciben un campo `DateOnly? BusinessDate` (nulo en eventos históricos). El estado y los proyectores usan `BusinessDate ?? DateOnly.FromDateTime(OccurredAt)`. No se migran eventos ni se rompe el deserializador.
- *Alternativa:* reemplazar `OccurredAt` por la fecha contable. Mezcla fecha de negocio con instante técnico y rompe los datos existentes.
- Alcance exacto por evento: la tarea 1.1 inventaría cada `UtcNow` en Domain/Application y lo clasifica como negocio o técnico antes de tocar nada.

### D6. Avance: reglas y modo transitorio
Reglas del aggregate: la nueva fecha debe ser estrictamente posterior a la vigente y el motivo es obligatorio. No hay tope de salto en la primera versión: avanzar varios días en una sola llamada es válido para pruebas, porque el devengo calcula el periodo completo; el riesgo se documenta.
- `BusinessDate:AdvanceMode` = `Manual` | `FollowSystemClock` (por defecto `FollowSystemClock`).
- `FollowSystemClock`: un `BackgroundService` compara la fecha vigente con la fecha UTC del reloj real tras la hora de corte configurada (por defecto 00:00 UTC) y registra un `BusinessDateAdvanced` por día pendiente, con actor `system`. Esto evita que producción deje de devengar antes de que exista `EodRun`, y se retirará cuando el cierre diario orqueste el avance.
- *Alternativa:* solo avance manual. Dejaría producción sin devengos si nadie avanza la fecha.

### D7. API de administración
`GET /api/v1/admin/business-date` y `POST /api/v1/admin/business-date/advance` (`{ toDate, reason }`) como endpoints delgados que delegan en MediatR. Sin autenticación por ahora, igual que el resto de `/admin` (pendiente en `api-authentication`).

### D8. Los endpoints manuales de devengo usan el proveedor
Los dos `accrue-interest` manuales pasan a `IBusinessDateProvider` y devuelven un campo `skipped` con la razón cuando el periodo es de 0 días, para distinguir "omitido" de "devengó cero".

### D9. Conformidad arquitectónica
`D00ConformanceTests` se extiende con una prueba por reflexión: los jobs y los handlers de comandos de negocio no tienen `TimeProvider` en el constructor, y un escaneo de fuentes de `Domain` y de los handlers prohíbe `DateTime.UtcNow`/`DateTimeOffset.UtcNow` fuera de una lista explícita de marcas técnicas (`OccurredAt` de `DomainEvent`, auditoría).

### Ajustes decididos al implementar (2026-11-16)

- **Preguntas abiertas resueltas por el usuario:** corte a medianoche de Costa Rica (UTC-6, configurable con `BusinessDate:CutoffUtcOffsetHours`); sin tope de días por avance manual; fecha valor diferida a `general-ledger`.
- **D4 revisada (cómo llega la fecha a los aggregates):** en vez de añadir un parámetro de fecha a cada método, los aggregates tienen una propiedad `BusinessDate` que los repositorios fijan al cargar (`WithBusinessDate`) a partir de `IBusinessDateProvider`. Así todo handler, job o endpoint que obtiene un aggregate del repositorio opera con la fecha contable sin cambiar firmas, y no hay un camino que olvide pasarla. Para aggregates construidos a mano (pruebas) la propiedad cae al reloj real; el código de aplicación no depende de ese respaldo. `Create(...)` recibe `businessDate` opcional porque aún no hay carga.
- **D5 refinada:** `BusinessDate` es un campo del `DomainEvent` base (`DateTime?`, solo parte de fecha), estampado por `Apply` en todos los eventos nuevos, y no un campo por evento. Los campos de fecha de negocio que ya existían (`DisbursedAt`, `PaidOffAt`, `FailedAt`, `PaidAt`, `ActivatedAt`, etc.) se alimentan de la fecha contable. `ApplyEvent` ya no lee el reloj: `LastPaymentDate` y `DefaultedAt` salen de `e.BusinessDate ?? e.OccurredAt`.
- **Caché:** el proveedor usa una caché corta (5 s) compartida entre scopes, invalidada en cada avance local, para no releer el stream en cada carga de aggregate dentro de un job. Es un valor derivado del stream, no una fuente de verdad. En multi-instancia el atraso máximo es el TTL.
- **Conteo de días de atraso:** `GetOverdueInstallment` pasó de `(asOf - dueDate).Days` a días de calendario (`asOf.Date - dueDate.Date`), porque con la fecha contable a medianoche la resta con hora perdía un día.
- **Inventario del reloj (tarea 1.1):**
  - *Negocio, ahora con fecha contable:* `LoanContractAggregate` (calendario en `Create`, `DisbursedAt`, `FailedAt`, `PaidOffAt`, días de atraso, reestructuración, `LastPaymentDate`, `DefaultedAt`); `RevolvingCreditAggregate` (`ActivatedAt`, `DrawnAt`, `PaidAt`, `FrozenAt`, `UnfrozenAt`, `ClosedAt`, fecha del estado de cuenta); los siete jobs; handlers de confirmación y falla de desembolso, reclasificación de riesgo y monto de liquidación; endpoints `accrue-interest` y `generate-statement`.
  - *Técnico o administrativo, se queda en el reloj (lista de excepciones del test de conformidad):* `DomainEvent.OccurredAt`, `AuditEntry.OccurredAt`, `CustomerCreditProfile.CreatedAt/UpdatedAt`, `CooperativeMemberAggregate` (alta, suspensión, reincorporación, retiro: administrativos, fuera de este tramo), marcas de pago de `SubmitPayment*` (`rm_payment_tracking`, fuera de alcance, `payment-channel-hardening`), `AcceptedAt`, `GeneratedAt`/`IssuedAt` de documentos, `ExpiresAt` de enlaces y `UpdatedAt` de tasas de referencia.

## Risks / Trade-offs

- **[Salto grande de fecha en producción]** devenga muchos días de golpe → el avance es por endpoint administrativo, queda auditado, y la fecha no retrocede; se evaluará un tope o doble control en `maker-checker`.
- **[Dos instancias avanzando a la vez en `FollowSystemClock`]** → la concurrencia optimista del stream deja pasar solo un avance por versión; el perdedor relee y no repite.
- **[Fecha contable atrasada respecto al reloj real]** (worker detenido o modo `Manual`) → los jobs corren con la fecha vieja y no devengan; mitigación: advertencia en el health check si la diferencia supera un umbral configurable y el modo no es `Manual`.
- **[Mezcla de fecha de negocio y marcas técnicas al reemplazar `UtcNow`]** → inventario clasificado en la tarea 1.1 y test de conformidad con lista de excepciones explícita.
- **[Proyectores con `BusinessDate` y reconstrucción]** → `ProjectionReconstructionTests` debe seguir verde, y se añade un caso con eventos con y sin `BusinessDate`.
- **[Pruebas existentes con `FakeTimeProvider`]** → se reemplazan por un doble de `IBusinessDateProvider`; algunas pruebas pasarán a recibir la fecha de forma explícita.
- **[Lectura del stream en cada job/comando]** → costo de una lectura de pocos eventos; se medirá y se añadirá snapshot si hace falta.

## Migration Plan

1. Desplegar el código: no hay migraciones de esquema; el stream `BusinessDay` se abre solo en la primera lectura.
2. La primera apertura fija la fecha contable en la fecha UTC del reloj real, de modo que el devengo continúa sin saltos ni retrocesos respecto de hoy.
3. Con `FollowSystemClock` por defecto, el comportamiento observable de producción no cambia; el modo `Manual` se activa solo en desarrollo y pruebas.
4. Rollback: revertir el despliegue; los eventos `BusinessDay` y los campos `BusinessDate` aditivos son ignorados por la versión anterior y no corrompen nada.
5. Después del despliegue, actualizar el manual de Postman con el flujo de avance de fecha para pruebas.

## Open Questions

- Hora de corte por defecto: 00:00 UTC equivale a las 18:00 en Costa Rica, lo que hace que el "día" de negocio cambie a media tarde local. ¿Se prefiere un corte fijo en hora de Costa Rica mientras no exista `jurisdiction-profile`?
- ¿Se pone un tope de días por salto en el avance manual, o se deja libre hasta `maker-checker`?
- Fecha valor: ¿se incluye ya el campo en los eventos o se difiere a `general-ledger`? (propuesta: diferir).
