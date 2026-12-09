# FinancialInsights: importación de estados de cuenta

Servicio .NET 10 con Domain, Application, Infrastructure y Api, con las convenciones de Wallet: agregados que
devuelven `Result`, handlers de Wolverine, controllers delgados, código de Wolverine pregenerado (Static en
producción) y outbox. Registra archivos ya subidos a CloudStorage, los procesa con OCR local más un modelo de
OpenAI y guarda movimientos **sugeridos** que el staff revisa. No calcula impuestos ni es asesoría fiscal.

## Dominio

- `ImportBatch` (raíz del agregado): de 1 a 20 archivos distintos de un cliente, `Source` (`Staff` o `Portal`),
  `CreatedBy` (procedencia, el retiro de empleados no lo toca). Sus `ImportDocument` solo cambian de estado por
  métodos del agregado: `AwaitingScan → Ready → Processing → Completed | NeedsReview | Failed`, y
  `AwaitingScan → Rejected`. Se puede reintentar un `Failed`, y también un `NeedsReview` retenido sin analizar por
  una causa pasajera (`TenantAiLimit`, `OpenAiIncomplete`, `AccessChanged`), siempre que nunca se llamara al modelo.
  Un documento ya analizado no se reintenta ni se reprocesa.
- Un documento analizado guarda lo que quedó sin leer: `UnreadPages` (páginas de un tramo que el modelo cortó) y
  `DiscardedSuggestions` (sugerencias con fecha mal formada, página fuera de rango o datos inválidos). Con cualquiera
  de los dos mayor que cero queda en `NeedsReview`.
- Mismo archivo dos veces: el documento guarda el SHA-256 del archivo (`ContentHash`, lo da CloudStorage al terminar
  el escaneo). Si el cliente ya tiene un documento vivo con ese contenido, el alta responde 409
  `Import.FileAlreadyRegistered` antes de gastar IA; si el hash se conoce después (archivo del portal que aún se
  escaneaba), ese documento queda `Rejected` con motivo `DuplicateFile`. Un documento rechazado, fallido o retenido
  sin analizar no bloquea: su contenido se puede volver a enviar. El mismo PDF para otro cliente sí se acepta, y los
  documentos registrados antes de guardar el hash no se comparan.
- Cuando el último documento llega a un estado final, el lote levanta `ImportBatchCompletedDomainEvent` una vez por
  ciclo (`CompletionNotifiedAtUtc`); un reintento manual abre un ciclo nuevo.
- `FinancialMovement` (sugerencia con `RequiresReview=true`) y `AiProcessingReservation` (cupo mensual de IA, una
  por documento: un reintento nunca vuelve a cobrar).

## Endpoints

Staff (`TenantEmployee`, `TenantAdmin`, `PlatformAdmin`):

| Método | Ruta | Permiso | Rate limit |
|---|---|---|---|
| POST | `/financial/import-batches` `{ customerId, fileIds }` | `financial.import` | `financial.i.import_batch_create` |
| GET | `/financial/import-batches?customerId=&status=&page=&pageSize=` | `financial.view` | `financial.f.import_batch_read` |
| GET | `/financial/import-batches/{batchId}` | `financial.view` | `financial.f.import_batch_read` |
| POST | `/financial/import-batches/{batchId}/documents/{documentId}/retry` | `financial.import` | `financial.i.import_document_retry` |

Análisis por cliente (`TenantEmployee`, `TenantAdmin`): junta todas las importaciones del cliente. Nada se guarda ni se cachea: los totales se suman en la base al leer, así una corrección se refleja al instante.

| Método | Ruta | Permiso | Rate limit |
|---|---|---|---|
| GET | `/financial/customers/{customerId}/summary` | `financial.view` | `financial.f.customer_insights_read` |
| GET | `/financial/customers/{customerId}/movements?sort=&page=&pageSize=` | `financial.view` | `financial.f.customer_insights_read` |
| GET | `/financial/customers/{customerId}/movements/export?sort=` | `financial.view` | `financial.h.customer_movements_export` |

- Filtros comunes (query, todos opcionales): `from`, `to`, `batchId`, `documentId`, `category`, `direction` (`credit`/`debit`), `status`, `search` (descripción, categoría o importe), `currency`, `account` (últimos 4 dígitos de la cuenta, o `unidentified` para los estados sin cuenta identificada) y `possibleDuplicate` (`true`: solo los posibles duplicados; `false`: el resto).
- `summary`: por moneda (nunca se suman entre sí) ingresos, gastos, neto, totales por categoría, totales por día y los 4 mayores movimientos; además el avance de revisión, los estados de cuenta del cliente con el periodo que cubren y los meses con movimientos. Estados y meses no dependen del filtro.
- Un movimiento `Excluded` aparece en la tabla y en el avance de revisión, pero no suma en ningún total.
- Posible duplicado: un movimiento con el mismo día, monto, sentido, moneda y descripción (sin mirar mayúsculas) en **otro** estado de cuenta del cliente. Sale como `possibleDuplicate` en cada fila de `movements`, como columna del CSV y como `summary.review.possibleDuplicates`. No se guarda: se calcula al leer, sigue sumando hasta que alguien lo excluya, y al excluir una de las copias la marca se quita de las dos. Dos cargos iguales dentro del mismo estado no se marcan.
- `summary.currencies[]` trae `incomeCount` y `expenseCount` (cuántos movimientos son entradas y salidas).
- `summary.statements[]` trae también `pagesRead` (la página más alta de la que salió un movimiento), `unreadPages`, `discardedSuggestions` y `canRetry` (el documento está en un estado reintentable y nunca llamó al modelo: el botón "Try again" va a funcionar).
- `summary.statements[].reviewReason`: por qué un estado ya analizado pide revisión. Hoy solo `OverlappingPeriod` (otro estado analizado de la misma cuenta cubre parte del mismo periodo; compartir solo el día de corte no cuenta). Sus movimientos se guardan igual.
- Cada estado de `summary.statements` trae además lo que el documento declara de sí mismo, cuando el modelo lo leyó: `institutionName`, `accountLast4`, `accountType` (`checking`, `savings`, `credit_card`, `loan`, `other`), `statementStart` y `statementEnd`. Todo opcional; los documentos analizados antes de guardarlo vienen vacíos. De la cuenta solo se guardan los últimos 4 dígitos, nunca el número.
- `movements`: `sort` admite `date`, `amount`, `description` y `category`; un guion delante invierte el orden (`-amount`). Por omisión, lo más reciente primero. Página de 1 a 100 (20 por omisión).
- `movements/export`: CSV (`text/csv`, UTF-8 con BOM, CRLF) con los mismos filtros y el mismo `sort` de la tabla, sin paginar. Columnas: `Date`, `Description`, `Direction` (`Income`/`Expense`), `Amount`, `Currency`, `Category`, `Review status`, `Source page`, `Edited`, `Possible duplicate`. Incluye los excluidos, con su estado. Un texto que empieza por `=`, `+`, `-` o `@` sale con un apóstrofo delante para que la hoja de cálculo no lo ejecute como fórmula. El nombre del archivo lleva las fechas del filtro, nunca el nombre del cliente. Tope de 50 000 filas: por encima responde 422 `Import.Movement.ExportTooLarge` en vez de cortar el archivo.

Corrección de movimientos (`TenantEmployee`, `TenantAdmin`). El empleado no trae estos permisos: se conceden con un rol personalizado.

| Método | Ruta | Permiso | Rate limit |
|---|---|---|---|
| PATCH | `/financial/movements/{movementId}` `{ expectedVersion, description?, category?, status?, reason? }` | `financial.movements.edit` | `financial.i.movement_edit` |
| PATCH | `/financial/movements/{movementId}/amount` `{ expectedVersion, …, amount?, direction?, transactionDate?, reason }` | `financial.movements.edit` + `financial.movements.edit_amounts` | `financial.i.movement_edit` |
| POST | `/financial/movements/review` `{ movementIds (1–200), status, reason? }` | `financial.movements.edit` | `financial.i.movement_review` |
| GET | `/financial/movements/{movementId}/history` | `financial.view` | `financial.f.movement_read` |
| GET | `/financial/movements/categories` | `financial.view` | `financial.f.movement_read` |

- `status`: `NeedsReview`, `Reviewed` o `Excluded` (se conserva y se ve, pero no suma). Excluir pide `reason`; cambiar importe, dirección o fecha también.
- Corregir una fila pendiente la deja en `Reviewed`, salvo que se envíe otro `status`.
- `expectedVersion` es la `version` que devolvió la última lectura; si otra persona cambió la fila responde 409 (`Import.Movement.VersionConflict` o `Persistence.ConcurrencyConflict`).
- El historial (`FinancialMovementChanges`) es solo de inserción: una fila por campo, con el valor anterior, el nuevo, el motivo, quién y cuándo. Un documento ya analizado no se reprocesa, así que una corrección nunca se pisa.
- Categorías: catálogo cerrado en `MovementCategories` (32 nombres, con `Uncategorized`). `categories` lo devuelve en el orden en que se ofrece. La IA elige de esa lista (`enum` en el esquema `financial_movements_v2`) y al corregir solo vale un nombre del catálogo (`Import.Movement.InvalidCategory` si no). Los textos guardados antes del catálogo no se reescriben: toda lectura (lote, tabla, resumen, CSV, filtro `category` y búsqueda) los traduce con la tabla de alias, y lo que no se reconoce se lee como `Uncategorized`. El historial guarda el texto original. Límite conocido: ordenar por categoría usa el texto guardado, así que las filas anteriores al catálogo pueden quedar fuera de su sitio.

Portal (`CustomerPortal`, siempre sobre su propio `customer_id` del JWT):

| Método | Ruta | Permiso | Rate limit |
|---|---|---|---|
| POST | `/financial/portal/import-batches` `{ fileIds }` | `financial.portal.import` + `cloudstorage.file.upload` | `financial.i.portal_import_batch_create` |
| GET | `/financial/portal/import-batches?page=&pageSize=` | `financial.portal.import` | `financial.f.import_batch_read` |
| GET | `/financial/portal/import-batches/{batchId}` | `financial.portal.import` | `financial.f.import_batch_read` |

Los enums viajan como texto. Los errores son `{ code, message }` (`Import.*`, `Tenant.Inactive`,
`Financial.ModuleUnavailable`, `Financial.PermissionDenied`). Cupos: crear 60/10 min por usuario (portal 30/10
min) con tope de 600/10 min por oficina; reintentar 60/10 min; lecturas 300/min por usuario y 3000/min por
oficina. Las cuotas escalan por plan con `RateLimit:EnforceTierQuotas`.

## Acceso sin llamadas en vivo a Auth ni a Customer

- **Permisos**: `[HasPermission]` lee la proyección local `UserPermissionsProjection` (eventos de Auth; si falta
  la fila, pull M2M a `internal/tenants/{t}/users/{u}/permissions-snapshot`). El retiro o la desactivación de un
  usuario la inactiva (`UserLifecyclePermissionsProjectionConsumer`).
- **Módulo**: el gate de módulo (`Authorization:ModuleGate`) exige `financial_insights`; el portal además
  `documents`. Ambos se leen de `TenantEntitlementsProjection`.
- **Clientes**: directorio local `CustomerDirectoryProjection` (eventos de Customer, incluida la importación masiva)
  y visibilidad por asignación (`CustomerAssignmentProjection`, kit compartido con Notes/Tasks): sin
  `customers.view_all` el staff solo ve clientes asignados (`FinancialInsights:CustomerVisibility:Enabled`).
- **CloudStorage**: la única consulta remota del registro es `GET storage/files/{id}` con el token del usuario,
  porque el dueño y el estado del escaneo viven allá (`IImportFileGateway`).

## Plan y cupo mensual de IA

La proyección del plan guarda módulos, `PlanCode` y `financial.documents_per_month` (tope de documentos con IA por
mes; si el plan no envía la clave se usa `FinancialProcessing:MaxDocumentsPerTenantMonth`). Se alimenta con
`TenantEntitlementsChangedIntegrationEvent` y se repara por M2M con
`GET internal/tenants/{tenantId}/entitlements` de Subscription (`SubscriptionClient:BaseUrl`):

- **Al vuelo**: si falta la fila, staff, portal y worker la traen antes de decidir. Solo si Subscription no
  responde el registro devuelve 503 `Import.EntitlementsUnavailable` (nunca se acepta un lote que el worker
  luego dejaría esperando).
- **`TenantEntitlementsReconciliationJob`**: un minuto después del arranque y luego cada 6 h, refresca los
  tenants conocidos (directorio u oficinas con lotes) sin fila o con fila más vieja que el intervalo. Un tenant
  por scope; idempotente (aplica revisiones iguales o más nuevas). `FinancialInsights:EntitlementsReconciliation`.

## Reconciliaciones de clientes

- `TenantCustomerFullReconciliationJob` (12 h): re-pagina `internal/customers/reconciliation` (todos los
  tenants, token de la PlatformTenant) y agrega o refresca filas. Cubre clientes creados antes del servicio.
- `CustomerDirectoryReconciliationJob` (6 h): completa nombres de clientes que llegaron sin él.
- `CustomerAssignmentReconciliationJob` (kit compartido, 12 h): asignaciones desde Customer.

## Worker de OCR

`FinancialOcrWorker` toma un documento listo por vuelta con un UPDATE condicionado (dos instancias no toman el
mismo), revisa oficina, cliente y plan, descarga con URL firmada de host permitido, extrae texto localmente
(CSV/XLSX; `pdftotext` y Tesseract en PDF e imágenes), reserva el cupo en una transacción serializable y llama
al modelo. El resultado se registra con los comandos `CompleteImportDocumentCommand` / `StopImportDocumentCommand`:
una unidad por transacción con outbox. Nunca registra URLs firmadas ni contenido del documento.

Antes de llamar al modelo, `AccountNumberMasker` tapa los números de cuenta del texto y deja los últimos 4
(`····1234`): solo un número de 8 o más dígitos pegado a un rótulo de cuenta (Account, Acct, Routing, Cuenta,
IBAN), y después ese mismo número en todo el documento. Montos, fechas, cheques y referencias no se tocan. Se
apaga con `FinancialProcessing:MaskAccountNumbers=false`. Límite: una página que viaja como imagen no se tapa.
El modelo devuelve además banco, últimos 4, tipo de cuenta y periodo del estado; los tramos van en serie y el
periodo leído en el primero se pasa a los siguientes para que no adivinen el año.

Si el modelo corta la respuesta de un tramo, se conservan los movimientos de los demás y el documento anota las
páginas que faltaron. Solo si se cortan todos los tramos el documento queda retenido con `OpenAiIncomplete`.

Cada vuelta, antes de tomar un documento:

- Un documento que lleva 30 minutos en `Processing` (worker caído o reiniciado) pasa a `Failed` con `Interrupted` y,
  en el mismo guardado, devuelve el cupo que tomó y no usó. Así se puede reintentar.
- Un documento del portal que espera el escaneo más de `FinancialProcessing:PendingScanSweepMinutes` (15) se consulta
  en CloudStorage con el token del servicio, como mucho cada 5 minutos, por si el aviso del escaneo se perdió
  (`SettlePendingScanCommand`): pasa a `Ready`, o a `Rejected` si el archivo no sirve o ya estaba importado. Si tras
  `PendingScanTimeoutHours` (24) el archivo sigue sin escanearse, se rechaza con `ScanTimeout` y el lote puede cerrar.
  Si CloudStorage no contesta no se decide nada.

## Eventos

Consume (cola `financial-insights-events`): permisos y ciclo de vida de usuarios (Auth), entitlements
(Subscription), alta/estado/nombre de oficinas (Tenant), clientes y asignaciones (Customer), y el resultado del
escaneo de archivos (CloudStorage).

Publica `FinancialImportBatchCompletedIntegrationEvent` (exchange `taxvision-events`) una vez por ciclo de cierre
de un lote, en la misma transacción que el cambio de estado: `BatchId`, `CustomerId`, `CreatedByUserId`, `Source`
(`Staff`/`Portal`), conteos `CompletedDocuments`, `NeedsReviewDocuments`, `FailedDocuments`,
`RejectedDocuments` y `CompletedAtUtc`.

## Configuración

`ConnectionStrings__Default`, `ConnectionStrings__Redis`, `RabbitMq__Uri`, `Jwt__PublicKeyPath`,
`Services__Auth__BaseUrl`, `Services__Customer__BaseUrl`, `Services__CloudStorage__BaseUrl`,
`SubscriptionClient__BaseUrl`, `ServiceAuthClient__ClientId/ClientSecret` (cliente M2M `financial-insights-worker`
registrado en Auth) y `OpenAI__ApiKey` (sin clave el worker queda inactivo). En desarrollo todo sale de los
user-secrets `taxvision-financialinsights-development`; no pegar secretos en `appsettings.json`.

## Verificación

```powershell
dotnet build src/Services/FinancialInsights/TaxVision.FinancialInsights.Api/TaxVision.FinancialInsights.Api.csproj -c Release
dotnet test deploy/tests/TaxVision.FinancialInsights.Tests/TaxVision.FinancialInsights.Tests.csproj
# Tras cambiar un handler:
powershell -ExecutionPolicy Bypass -File scripts\codegen\regenerate-wolverine-code.ps1 -Service FinancialInsights
```
