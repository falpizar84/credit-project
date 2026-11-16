## 1. Inventario y preparación

- [x] 1.1 Inventariar cada uso de `UtcNow`/`TimeProvider` en Domain, Application y endpoints, y clasificarlo como fecha de negocio o marca técnica; documentar la lista en `design.md`
- [x] 1.2 Verificar que `event_streams.stream_type` y `stored_events` aceptan un tipo nuevo (`BusinessDay`) sin migración, y definir `ContractStreamTypes`/constante propia sin afectar al catálogo de contratos
- [x] 1.3 Decidir las preguntas abiertas del diseño (hora de corte, tope de salto, fecha valor) con el usuario

## 2. Dominio: aggregate `BusinessDay`

- [x] 2.1 Crear eventos `BusinessDayOpened` y `BusinessDateAdvanced`
- [x] 2.2 Crear `BusinessDayAggregate` y su estado: apertura, avance solo hacia adelante, motivo obligatorio, rehidratación
- [x] 2.3 Pruebas de dominio: apertura, avance válido, retroceso, misma fecha, motivo vacío, rehidratación

## 3. Infraestructura: repositorio y proveedor

- [x] 3.1 Definir `IBusinessDayRepository` en Domain e implementarlo en Infrastructure sobre `IEventStore`, con id de stream determinista por ámbito
- [x] 3.2 Definir `IBusinessDateProvider` en Application e implementarlo con apertura perezosa y resolución de colisión por concurrencia
- [x] 3.3 Registrar los servicios en DI y retirar `TimeProvider` del uso de negocio (se mantiene para marcas técnicas)
- [x] 3.4 Prueba de integración con Postgres: apertura concurrente sin duplicados, avance, avances concurrentes con un solo ganador

## 4. Avance: comando, modo y worker

- [x] 4.1 Comando `AdvanceBusinessDate` (MediatR + validador) y consulta de la fecha vigente
- [x] 4.2 Opciones `BusinessDate:AdvanceMode` y hora de corte; valores por defecto en `appsettings`
- [x] 4.3 `BusinessDateAdvanceWorker` para el modo `FollowSystemClock`, avance día por día con actor `system`
- [x] 4.4 Advertencia de health check cuando la fecha contable se atrasa respecto al reloj fuera del modo `Manual`
- [x] 4.5 Pruebas: modo manual no avanza, modo reloj avanza, recuperación tras varios días apagado

## 5. Eventos y agregados con `BusinessDate`

- [x] 5.1 Añadir `BusinessDate` aditivo (nulo en históricos) a los eventos de préstamo y revolvente clasificados como negocio en 1.1
- [x] 5.2 Los métodos de `LoanContractAggregate` y `RevolvingCreditAggregate` reciben la fecha contable como parámetro en lugar de leer `UtcNow`; `ApplyEvent` no lee el reloj
- [x] 5.3 Confirmar idempotencia por (contrato, fecha contable) en devengo, mora y clasificación
- [x] 5.4 Pruebas de dominio: eventos nuevos con fecha, rehidratación de eventos históricos sin fecha, sin regresiones respecto de las 10 pruebas que ya fallaban por motivos ajenos

## 6. Aplicación: jobs, handlers y endpoints

- [x] 6.1 Los siete jobs piden la fecha contable una vez por ejecución y no inyectan `TimeProvider` para decidir
- [x] 6.2 Handlers de pago, confirmación y falla de desembolso, reclasificación y consultas de documentos usan `IBusinessDateProvider`
- [x] 6.3 Los endpoints `accrue-interest` (préstamo y revolvente) usan la fecha contable y devuelven `skipped` con razón cuando el periodo es de 0 días
- [x] 6.4 Endpoints `GET /admin/business-date` y `POST /admin/business-date/advance`, delgados, vía MediatR
- [x] 6.5 Actualizar las pruebas de jobs y handlers para usar un doble de `IBusinessDateProvider`

## 7. Proyectores y reconstrucción

- [x] 7.1 Los proyectores usan `BusinessDate ?? fecha de OccurredAt` para las columnas de negocio
- [x] 7.2 Extender `ProjectionReconstructionTests` con eventos con y sin `BusinessDate`; debe seguir idéntica la reconstrucción

## 8. Conformidad y verificación

- [x] 8.1 Extender `D00ConformanceTests`: jobs y handlers de negocio sin `TimeProvider`; ausencia de `UtcNow` de negocio fuera de la lista de excepciones
- [x] 8.2 Prueba de integración del flujo completo: crear, desembolsar, confirmar, avanzar la fecha un día y devengar un día de interés
- [x] 8.3 Correr la suite sin E2E (`FullyQualifiedName!~E2E`) y confirmar que no aparecen fallos nuevos (422 pruebas: 412 pasan; fallan las 10 de siempre)
- [ ] 8.4 Las E2E las corre el usuario y comparte el resultado

## 9. Documentación y cierre

- [x] 9.1 Actualizar `CLAUDE.md` con la fecha contable, el proveedor y la regla de no usar el reloj para decidir
- [x] 9.2 Actualizar `Docs/guia-core-bancario.md`: D-08 y la hoja de ruta (el tramo `business-date` hecho, `business-day-and-eod` pendiente)
- [x] 9.3 Actualizar `Docs/manual-pruebas-postman.md` con el flujo de avance de fecha y el devengo al día siguiente
- [x] 9.4 Respaldo del homelab (`Scripts/backup-homelab-db.sh`) antes de probar contra la base real
