## Context

El RiskEngine de CRM (`Src/Crm`, EF Core, Clean Architecture con MediatR y `Result<T>`) expone hoy 4 endpoints: `POST /risk-rules`, `POST /risk-matrices`, `POST /risk-matrices/{id}/activate` y `POST /risk-evaluations`. El frontend necesita mantenimiento completo y no puede reemplazar su data dummy.

Estado actual relevante:

- `IRiskMatrixRepository` ya tiene `ListAsync`, `GetByIdAsync` y `UpdateAsync`. `IRiskRulesRepository` solo tiene `AddAsync`, `GetByIdAsync` y `ListAllAsync`.
- `RiskMatrixError.NotEditable` existe pero no se usa.
- `CreateRiskMatrixDto` no acepta `PricingBands`, aunque la entidad los tiene (jsonb).
- `RiskMatrix.Status`: `Draft` / `Active` / `Superseded`. La activación ya deja la matriz vigente en `Superseded`.
- Las evaluaciones guardan `RiskMatrixId` y `RiskMatrixVersion` (auditoría).
- La FK `risk_matrix_rules_rule_id_fkey` no declara `OnDelete`; al ser requerida, EF aplica cascada por defecto, por lo que un `DELETE` de regla sin guarda eliminaría filas de `risk_matrix_rules` de matrices activas.
- Los endpoints se descubren por reflexión (`IEndpoint`), versionados `api/v1`; no se toca `Program.cs`.

## Goals / Non-Goals

**Goals:**
- Exponer listado y detalle de reglas y matrices.
- Permitir modificar y eliminar reglas sin comprometer matrices vigentes ni la auditoría.
- Permitir "editar" una matriz mediante nueva versión, respetando la inmutabilidad de `Active` y `Superseded`.
- Permitir eliminar matrices `Draft`.
- Mantener las reglas de negocio en el dominio.

**Non-Goals:**
- No hay `PUT` de matrices ni edición en sitio de matrices que no sean `Draft`.
- No se cambia el flujo de activación ni el motor de evaluación.
- No se agregan filtros, paginación ni búsqueda más allá del filtro `status` en matrices.
- No se toca Core (`Src/Core`) ni el gateway.

## Decisions

**1. Las matrices se versionan, no se editan.**
`POST /risk-matrices/{id}/new-version` crea un `Draft` con `Version = source.Version + 1`. Acepta un body opcional con cambios (nombre, umbrales, `RuleIds`, `PricingBands`); lo omitido se copia de la fuente. La fuente no cambia hasta que el nuevo `Draft` se active, momento en que `ActivateRiskMatrixCommand` la pasa a `Superseded`.
*Alternativa descartada:* `PUT` que versiona solo cuando la matriz no es `Draft`. Se descarta porque no es idempotente y devuelve un `Id` distinto al enviado.
*Alternativa descartada:* `PUT` en sitio solo para `Draft`. Se descarta por decisión de producto: las matrices no se actualizan. Un `Draft` con error se elimina y se recrea, o se versiona.

**2. Invariantes en el dominio.**
`RiskMatrix.CreateNewVersion(...)` es un método de fábrica que valida umbrales, mínimo una regla y coherencia de bandas. `RiskMatrix.EnsureDeletable()` devuelve `RiskMatrixError.NotEditable` si el estado no es `Draft`. `RiskRule.Update(...)` valida peso y tipo, y `CreateRiskRuleCommand` se ajusta para reutilizar esa validación. Los handlers solo orquestan.

**3. Bloqueo de reglas por uso.**
- `PUT`: se rechaza (409, `RiskRuleError.InUse`) si la regla pertenece a alguna matriz `Active` o `Superseded`. Si está solo en `Draft` o en ninguna, se permite. `IRiskRulesRepository.IsUsedByNonDraftMatrixAsync(id)` responde la consulta.
- `DELETE`: decisión de producto confirmada: si la regla está usada o referenciada por **cualquier** matriz, en cualquier estado (incluso `Draft`), no se puede borrar. Es más estricto que el bloqueo de `PUT` porque borrar una regla de un `Draft` lo dejaría sin reglas e incumpliría el invariante "al menos una regla". `IRiskRulesRepository.GetReferencingMatricesAsync(id)` devuelve las matrices que la referencian (id, nombre, versión, estado).
- El error de `DELETE` debe ser explícito: 409 con código `RiskRule.InUse` y un mensaje que diga que la regla no puede eliminarse porque está referenciada, e indique las matrices que la usan (nombre, versión y estado). El frontend puede mostrarlo tal cual al usuario.
- Para cambiar una regla usada por una matriz vigente, se crea otra regla y una nueva versión de la matriz que la use.

**4. FK con `Restrict`.**
`risk_matrix_rules_rule_id_fkey` cambia a `OnDelete(DeleteBehavior.Restrict)` mediante migración EF de CRM. Es la segunda barrera si el chequeo del handler se salta. La FK a la matriz sigue en cascada, lo que permite borrar un `Draft` junto con sus filas de reglas.

**5. Consultas por proyección.**
`GET /risk-matrices` proyecta solo los campos de lista (sin `Include` de reglas) para evitar carga innecesaria. `GET /risk-matrices/{id}` devuelve `RiskMatrixDetailDto` con reglas ordenadas por `Order`, cada una con su peso, y las `PricingBands`.

**6. Contrato de errores.**
404 no encontrado, 400 validación, 409 regla en uso, 422 matriz no editable. Se mantiene el patrón `Result<T>` + `.Match()` de los endpoints existentes.

**7. `CreateRiskMatrixCommand` valida `RuleIds` existentes.**
Hoy solo confía en la FK y devolvería un error de persistencia. Se agrega verificación previa con `RiskRuleError.NotFound`. `CreateRiskMatrixDto` gana `PricingBands` opcional; el cambio es aditivo.

## Risks / Trade-offs

- [Migración de FK a `Restrict` puede fallar en datos con referencias huérfanas] → Revisar `risk_matrix_rules` antes de aplicar; la migración no borra datos, solo cambia la regla de borrado.
- [Aplicar cambios de esquema en CRM requiere `dotnet ef migrations add` manual] → Incluirlo como tarea explícita y verificar el SQL generado antes de aplicar.
- [Regla eliminable solo si no tiene referencias limita la limpieza de reglas viejas] → Es deliberado: protege auditoría. Se puede relajar luego con borrado lógico si producto lo pide.
- [`new-version` con `RuleIds` que no existen] → Se valida en el dominio/handler con `RiskRuleError.NotFound`.
- [Frontend ya asumió `PUT` de matrices en su modelo] → Se le entrega el contrato final; la edición pasa a "crear nueva versión" con formulario prellenado.
- [No hay proyecto de tests bajo `Src/Crm`] → Se crea `Src/Crm/Test/Crm.Tests` (la carpeta `Test` agrupa los proyectos de test de CRM) como parte de este change (ver Decisión 8).
- [Los handlers son `internal sealed`] → `Crm.Application` expone sus internals a `Crm.Tests` con `InternalsVisibleTo`.

**8. Proyecto de tests de CRM.**
Se crea `Src/Crm/Test/Crm.Tests` (la carpeta `Test` agrupa los proyectos de test de CRM), siguiendo el stack de `CreditSystem.Tests` para no introducir patrones nuevos: xUnit, FluentAssertions, NSubstitute y coverlet, con carpetas `Domain/`, `Application/` e `Infrastructure/`. Cobertura exigida: cada regla de la spec tiene al menos un test (cada escenario es un caso). Los tests de infraestructura verifican el comportamiento de la FK y de los repositorios contra PostgreSQL real con Testcontainers, porque el provider InMemory de EF no aplica FKs ni cascadas y no probaría el `Restrict`. Testcontainers es una dependencia nueva, solo de test, y requiere Docker, que el equipo ya tiene disponible.

## Open Questions

Ninguna.
