## Why

El swagger vivo del RiskEngine (CRM) solo expone 4 endpoints: crear regla, crear matriz, activar matriz y disparar evaluación. El frontend necesita el mantenimiento completo (listar, ver detalle, modificar y eliminar reglas y matrices) y hoy no puede reemplazar su data dummy por endpoints reales. La spec `risk-rules` ya define que las matrices son inmutables una vez activas y que "actualizar" una matriz crea una nueva versión, pero esa operación no existe en la API.

## What Changes

- Nuevos endpoints de lectura para reglas: `GET /risk-rules` y `GET /risk-rules/{id}`.
- Nuevos endpoints de escritura para reglas: `PUT /risk-rules/{id}` y `DELETE /risk-rules/{id}`, bloqueados con 409 cuando la regla pertenece a una matriz que no está en `Draft`.
- Nuevos endpoints de lectura para matrices: `GET /risk-matrices` (filtro opcional `status`) y `GET /risk-matrices/{id}` (detalle con reglas ordenadas y `PricingBands`).
- Nuevo endpoint `POST /risk-matrices/{id}/new-version`: clona una matriz a un `Draft` con `Version + 1`, aceptando cambios opcionales (nombre, umbrales, reglas, bandas).
- Nuevo endpoint `DELETE /risk-matrices/{id}`: solo permite matrices en `Draft`; `Active` y `Superseded` responden 422.
- **No hay `PUT` para matrices**: las matrices no se editan, se versionan.
- `CreateRiskMatrixDto` acepta `PricingBands` opcional (cambio aditivo, no rompe clientes existentes).
- La FK `risk_matrix_rules.risk_rule_id` pasa a `OnDelete(Restrict)` para evitar borrados en cascada silenciosos (migración EF de CRM).
- `CreateRiskMatrixCommand` valida que los `RuleIds` existan.

## Capabilities

### New Capabilities

Ninguna.

### Modified Capabilities

- `risk-rules`: se agregan los requisitos de consulta (listar y detalle) de reglas y matrices, modificación y eliminación de reglas con bloqueo por uso, creación de nueva versión de matriz y eliminación de matrices solo en `Draft`.

## Impact

- **Código**: `Src/Crm/Crm.Domain/RiskEngine`, `Crm.Domain/Abstractions/Persistence` (repositorios), `Crm.Application/RiskEngine`, `Crm.Infrastructure` (repositorios EF y `CrmDbContext`), `Crm.WebApi/Endpoints/RiskEngine`.
- **API**: 8 rutas nuevas bajo `api/v1` (tag `RiskEngine`); las rutas existentes conservan su contrato de éxito. **Cambio en errores de `POST /risk-matrices` y `POST /risk-matrices/{id}/activate`**: sus errores usan `ProblemDetails` (`title`/`detail`/`code`) en lugar del objeto `Error` crudo con 400. `POST /risk-matrices` puede responder 404 (regla inexistente); `activate` responde 404 (matriz inexistente) y 422 (`RiskMatrix.NotDraft`, matriz que no está en `Draft`).
- **Base de datos**: migración EF de CRM para la FK `risk_matrix_rules_rule_id_fkey` (`Restrict`).
- **Frontend**: debe modelar la edición de matrices como "crear nueva versión" y ajustar `IRiskEngineService` a las rutas finales (reemplaza el recorte de la Task 0.2).
