## 1. Proyecto de tests de CRM

- [x] 1.1 Crear `Src/Crm/Test/Crm.Tests/Crm.Tests.csproj` (la carpeta `Src/Crm/Test` agrupa los proyectos de test de CRM) (net9.0, xUnit, FluentAssertions, NSubstitute, coverlet, `Microsoft.NET.Test.Sdk`, mismas versiones que `CreditSystem.Tests`) referenciando `Crm.Domain`, `Crm.Application` y `Crm.Infrastructure`, con carpetas `Domain/`, `Application/` e `Infrastructure/`
- [x] 1.2 Agregar `Crm.Tests` a `CreditBackend.sln` bajo la carpeta de solución `Crm` (con subcarpeta `Test`); ajustar las rutas relativas de `ProjectReference` (`..\..\Crm.Domain\...`)
- [x] 1.3 Exponer internals de `Crm.Application` a `Crm.Tests` (`InternalsVisibleTo`) para probar los handlers `internal sealed`
- [x] 1.4 Agregar Testcontainers para PostgreSQL (solo en `Crm.Tests`) y una fixture compartida que levante el contenedor (Docker ya está disponible en el entorno del equipo) y aplique el esquema de CRM
- [x] 1.5 Test de humo que compile y ejecute (`dotnet test Src/Crm/Test/Crm.Tests`) antes de escribir tests de negocio
- [x] 1.6 Revisar `risk_matrix_rules` en la BD de CRM buscando referencias huérfanas antes de cambiar la FK

## 2. Dominio (`Crm.Domain/RiskEngine`)

- [x] 2.1 Agregar `RiskRuleError.InUse(ruleId, referencingMatrices)` (409) con mensaje explícito que indica que la regla no puede eliminarse porque está referenciada y lista cada matriz por nombre, versión y estado; agregar `RiskRuleError.NotEditableInUse` (409) para `PUT`; reutilizar `RiskMatrixError.NotEditable` para borrado de matrices no-`Draft`
- [x] 2.2 Agregar `RiskRule.Update(...)` con validación de peso y tipo; ajustar `CreateRiskRuleCommandHandler` para reutilizar esa validación
- [x] 2.3 Agregar `RiskMatrix.CreateNewVersion(...)` (fábrica: `Draft`, `Version + 1`, cambios opcionales, invariantes de umbrales, mínimo una regla y bandas coherentes)
- [x] 2.4 Agregar `RiskMatrix.EnsureDeletable()` (`NotEditable` si no es `Draft`)
- [x] 2.5 Tests de dominio (`Crm.Tests/Domain`): `RiskRule.Update` (peso cero o negativo, tipo desconocido, éxito); `CreateNewVersion` (sin cambios, con cambios, umbrales inválidos, sin reglas, bandas incoherentes, la fuente no se modifica, `Version + 1` desde fuentes `Draft`, `Active` y `Superseded`); `EnsureDeletable` (`Draft` ok, `Active` y `Superseded` fallan); mensaje de `RiskRuleError.InUse` (contiene el texto explícito y cada matriz con nombre, versión y estado)

## 3. Persistencia

- [x] 3.1 `IRiskRulesRepository`: agregar `UpdateAsync`, `RemoveAsync`, `IsUsedByNonDraftMatrixAsync` y `GetReferencingMatricesAsync`; implementar en `RiskRulesRepository`
- [x] 3.2 `IRiskMatrixRepository`: agregar `RemoveAsync` y `ListAsync(status?)` con proyección sin `Include` de reglas; implementar en `RiskMatrixRepository`
- [x] 3.3 Cambiar `risk_matrix_rules_rule_id_fkey` a `OnDelete(DeleteBehavior.Restrict)` en `CrmDbContext`
- [x] 3.4 Generar la migración EF de CRM (`dotnet ef migrations add RiskMatrixRuleRestrictDelete`) y revisar el SQL generado
- [x] 3.5 Tests de infraestructura contra PostgreSQL real (`Crm.Tests/Infrastructure`): la FK con `Restrict` impide borrar una regla referenciada aunque el handler se salte; `GetReferencingMatricesAsync` devuelve matrices en cualquier estado; `IsUsedByNonDraftMatrixAsync` distingue `Draft` de `Active` y `Superseded`; `ListAsync(status)` filtra y no carga reglas; borrar una matriz `Draft` elimina sus asociaciones y conserva las reglas; `PricingBands` se persiste y se lee (jsonb)

## 4. Aplicación (`Crm.Application/RiskEngine`)

- [x] 4.1 DTOs: `RiskMatrixDetailDto` (reglas ordenadas con peso y `PricingBands`), `UpdateRiskRuleDto`, `CreateRiskMatrixVersionDto` (campos opcionales); agregar `PricingBands` opcional a `CreateRiskMatrixDto`
- [x] 4.2 `ListRiskRulesQuery` y `GetRiskRuleByIdQuery`
- [x] 4.3 `UpdateRiskRuleCommand` con guarda 409 y validator
- [x] 4.4 `DeleteRiskRuleCommand`: rechaza con `RiskRule.InUse` (mensaje explícito) si alguna matriz, en cualquier estado, referencia la regla
- [x] 4.5 `ListRiskMatricesQuery(status?)` y `GetRiskMatrixByIdQuery`
- [x] 4.6 `CreateRiskMatrixVersionCommand(sourceId, changes?)` con validación de `RuleIds` existentes
- [x] 4.7 `DeleteRiskMatrixCommand` (solo `Draft`)
- [x] 4.8 Ajustar `CreateRiskMatrixCommand`: persistir `PricingBands` y validar que los `RuleIds` existan (404)
- [x] 4.9 Tests de aplicación (`Crm.Tests/Application`) con NSubstitute por cada handler y validator, cubriendo todos los escenarios de la spec: éxito, 404, 400, 409 y 422; incluir que `DeleteRiskRuleCommand` no llama a `RemoveAsync` ni a `SaveChangesAsync` cuando la regla está referenciada, y que el error trae las matrices que la usan

## 5. API (`Crm.WebApi/Endpoints/RiskEngine`)

- [x] 5.1 `GET /risk-rules` y `GET /risk-rules/{id}`
- [x] 5.2 `PUT /risk-rules/{id}` y `DELETE /risk-rules/{id}`
- [x] 5.3 `GET /risk-matrices?status=` y `GET /risk-matrices/{id}`
- [x] 5.4 `POST /risk-matrices/{id}/new-version` y `DELETE /risk-matrices/{id}`
- [x] 5.5 Mapear errores: 404, 400, 409 (regla en uso, con el mensaje explícito en el cuerpo), 422 (matriz no editable); mantener `WithTags("RiskEngine")`, `WithName` y `Produces` consistentes con los endpoints existentes
- [x] 5.6 Verificar que ningún endpoint `PUT /risk-matrices/{id}` esté registrado

## 6. Verificación

- [x] 6.1 Tests de API (host HTTP en memoria con TestServer, endpoints reales del RiskEngine y la fixture de PostgreSQL; sin RabbitMQ ni outbox) para las 8 rutas: códigos HTTP, cuerpo del 409 con `RiskRule.InUse` y mensaje explícito, 422 al borrar matriz `Active`, y 404/405 en `PUT /risk-matrices/{id}`
- [ ] 6.2 `dotnet build CreditBackend.sln` y `dotnet test CreditBackend.sln` en verde, incluidos los tests de Core sin cambios
- [x] 6.3 Revisar cobertura de `Crm.Tests` con coverlet sobre `Crm.Domain/RiskEngine` y `Crm.Application/RiskEngine`; ningún escenario de la spec sin test
- [x] 6.4 Revisar el swagger vivo: las 8 rutas nuevas aparecen bajo el tag `RiskEngine`

## 7. Entrega al frontend

- [x] 7.1 Publicar la tabla de rutas, DTOs y códigos de error, con la aclaración "las matrices no se editan, se versionan" y el formato del 409 de `DELETE /risk-rules/{id}`
- [ ] 7.2 Coordinar con el agente frontend el reemplazo del recorte de la Task 0.2 por las rutas finales
