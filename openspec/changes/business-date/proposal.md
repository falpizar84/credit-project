## Why

Hoy la "fecha" del sistema es el reloj del servidor: los jobs usan `TimeProvider.System`, los endpoints manuales de devengo usan `DateTime.UtcNow`, y los agregados y handlers estampan `UtcNow` en decisiones de negocio (~30 usos en Domain y Application). Eso contradice la decisión D-08 de `Docs/guia-core-bancario.md` (la fecha contable es un concepto del dominio y solo avanza por una acción explícita), impide probar un devengo sin esperar al día siguiente y bloquea el futuro cierre diario (`business-day-and-eod`), que necesita una fecha contable persistida de la cual colgar sus pasos.

## What Changes

- Nuevo aggregate **`BusinessDay`** event-sourced: su stream es la fuente de verdad de la fecha contable vigente. Eventos `BusinessDayOpened` y `BusinessDateAdvanced` (con quién, cuándo y por qué).
- Nueva abstracción **`IBusinessDateProvider`** que lee la fecha contable desde el stream. Reemplaza a `TimeProvider` en los jobs de negocio y a `DateTime.UtcNow` en los endpoints manuales de devengo.
- Los eventos de préstamos y revolventes que hoy dependen del reloj para decidir (desembolso, pago, devengo, mora) pasan a transportar un campo aditivo **`BusinessDate`**. Los eventos ya guardados siguen siendo válidos: sin `BusinessDate` se usa la fecha de `OccurredAt`.
- Los proyectores derivan sus columnas de negocio de `BusinessDate` cuando existe, manteniendo la reconstrucción determinista (D-00).
- Endpoints de administración: consultar la fecha contable vigente y **avanzarla** (solo hacia adelante, con motivo). Es lo que permite probar devengos sin esperar un día real.
- Modo de avance configurable como solución transitoria hasta el cierre diario: `Manual` o `FollowSystemClock` (un worker avanza la fecha cuando el reloj real cruza la hora de corte). Valor por defecto `FollowSystemClock`, para que producción no se detenga mientras no exista `EodRun`.
- El reloj real se conserva solo para marcas técnicas (`OccurredAt`, auditoría, tiempos de reintento).
- Se extiende `D00ConformanceTests`: ningún job ni handler de negocio inyecta `TimeProvider` ni lee `DateTime.UtcNow` para decidir.

**Fuera de alcance:** el orquestador `EodRun` con pasos y checkpoints, la zona horaria y la hora de corte por jurisdicción (dependen de `jurisdiction-profile`, bloqueado por Q-01), el calendario de feriados y la fecha valor. La fecha es única por ahora, con una clave de ámbito (`default`) preparada para separarla por entidad o jurisdicción.

## Capabilities

### New Capabilities
- `business-date`: fecha contable persistida como stream de eventos, su consulta, su avance controlado y su uso obligatorio en jobs, comandos y endpoints manuales de negocio.

### Modified Capabilities
<!-- Ninguna: el comportamiento de devengo y mora del contrato no cambia de reglas, solo de dónde toma la fecha; se describe en la nueva capacidad. -->

## Impact

- **Domain:** nuevo `Aggregates/BusinessDay` (+ eventos); campo `BusinessDate` aditivo en eventos de `LoanContract` y `RevolvingCredit`; métodos de los agregados reciben la fecha contable en vez de leer el reloj.
- **Application:** `IBusinessDateProvider`; los siete jobs y los handlers de pago, confirmación y falla de desembolso, reclasificación y consultas de documentos dejan de usar `TimeProvider`/`UtcNow` para decidir.
- **Infrastructure:** repositorio de `BusinessDay`, proveedor, worker de avance transitorio, proyectores (`LoanSummary`, `DelinquentLoans`, `RevolvingCreditSummary`, `PaymentHistory`) usando `BusinessDate`.
- **API:** `GET /api/v1/admin/business-date`, `POST /api/v1/admin/business-date/advance`; los endpoints `accrue-interest` toman la fecha del proveedor.
- **Datos:** sin migraciones de esquema (usa `event_streams`/`stored_events`); stream nuevo de tipo `BusinessDay`. Despliegue en Railway sin cambios previos requeridos.
- **Tests:** pruebas de dominio del aggregate, integración con Postgres, conformidad D-00 y ajuste de los dobles de tiempo existentes.
- **Docs:** `CLAUDE.md`, `Docs/guia-core-bancario.md` (D-08 y hoja de ruta) y el manual de pruebas Postman.
- **Orden:** se implementa después de cerrar y archivar `events-as-sole-source-of-truth` (pendiente la ejecución de las E2E).
