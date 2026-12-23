# Spec — ES-3: Fase 3 — Encolado (endpoints /v1/emails)

**Tipo:** código · **Impacto:** alto · **Ejecutor:** implement
**Depende de:** ES-2 — API key (`send`/`admin`, claims `source_app`/`api_client_id`), problem+json, `ErrorCodes`, `TestApiFactory`

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
La API acepta correos y los deja en la cola (`Queued`); todavía no los envía (eso es ES-4).
- `POST /v1/emails` (JSON con base64 o `multipart/form-data`), con `Idempotency-Key` obligatoria: nueva → `202`, repetida → `200` con el mismo correo, también bajo concurrencia.
- Plantilla (`key` o `legacyId`) + `body`: la plantilla suma destinatarios y pone el asunto; `body` pone el HTML. Plantilla sin `body`: se renderiza su HTML con `{{CLAVE}}` al encolar.
- `GET /v1/emails/{id}`, `GET /v1/emails` (búsqueda paginada), `POST /v1/emails/{id}/retry` y `/cancel`.
- Cada key ve solo los correos de su `SourceApp`; una key `admin` ve todos.
- Rate limit por IP (frena barridos de API keys, pendiente desde ES-2).

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `Mail.Api/Emails/Contracts/SendEmailRequest.cs` | crear | DTOs de entrada: `SendEmailRequest`, `EmailBodyRequest`, `EmailTemplateRequest`, `EmailAttachmentRequest` (ver Contratos) |
| `Mail.Api/Emails/Contracts/EmailResponses.cs` | crear | `EmailAcceptedResponse`, `EmailStatusResponse`, `EmailLastError`, `EmailTestMode`, `EmailSummary`, `EmailSearchResponse` |
| `Mail.Api/Emails/Contracts/EmailSearchQuery.cs` | crear | Parámetros de búsqueda (sin `metadata.*`, que se leen de la query) |
| `Mail.Api/Emails/EmailCodes.cs` | crear | Códigos de error del dominio de correo (ver Contratos) |
| `Mail.Api/Http/MailApiException.cs` | crear | Excepción con `Status`, `Code`, `Title` y extensiones opcionales; la traduce `MailApiExceptionHandler` |
| `Mail.Api/Emails/RecipientMerger.cs` | crear | Une destinatarios del pedido y de la plantilla, valida formato y quita repetidos entre To/CC/BCC. Puro, sin BD |
| `Mail.Api/Emails/TemplateRenderer.cs` | crear | Reemplazo `{{CLAVE}}` con valores codificados en HTML; clave sin dato → `TEMPLATE_DATA_MISSING`. Puro, sin BD |
| `Mail.Api/Emails/IEmailService.cs` | crear | Interfaz del caso de uso (ver Contratos) |
| `Mail.Api/Emails/EmailService.cs` | crear | Encolar, consultar, buscar, reintentar y cancelar; idempotencia y carrera con el índice único |
| `Mail.Api/Emails/EmailsSetup.cs` | crear | `AddMailEmails(this IServiceCollection, IConfiguration)`: registra servicio, store de adjuntos, opciones `Limits`/`Attachments` y límites de tamaño del request |
| `Mail.Api/Storage/IAttachmentStore.cs` | crear | Abstracción de almacenamiento de adjuntos subidos (adelantada de ES-5 #3: sin ella no hay dónde guardar los bytes al encolar) |
| `Mail.Api/Storage/DiskAttachmentStore.cs` | crear | Implementación en disco bajo `Attachments:Path` |
| `Mail.Api/Http/MailApiExceptionHandler.cs` | crear | `IExceptionHandler` que convierte `MailApiException` en problem+json con su `code` |
| `Mail.Api/Http/DisableFormValueBindingAttribute.cs` | crear | Resource filter que quita los value providers de form en la acción multipart, para aplicar el tope de tamaño antes de leer el form |
| `Mail.Api/Http/RateLimitSetup.cs` | crear | `AddMailRateLimit(this IServiceCollection, IConfiguration)`: límite fijo por IP, 429 problem+json `RATE_LIMITED` |
| `Mail.Api/Http/ErrorCodes.cs` | modificar | Agregar `RateLimited = "RATE_LIMITED"` (429) e `InvalidState = "EMAIL_INVALID_STATE"` (409) |
| `Mail.Api/Http/ProblemDetailsSetup.cs` | modificar | Mapear 409 → `EMAIL_INVALID_STATE` y 429 → `RATE_LIMITED` cuando no venga `code` |
| `Mail.Api/Controllers/EmailsController.cs` | crear | Endpoints `/v1/emails` (ver Contratos). Solo traduce HTTP ↔ servicio |
| `Mail.Api/Data/MailDbContext.cs` | modificar | Agregar la función `JsonValue` mapeada a `JSON_VALUE` (`HasDbFunction`). No cambia tablas ni requiere migración |
| `Mail.Api/Program.cs` | modificar | `AddMailEmails`, `AddMailRateLimit`, `AddExceptionHandler<MailApiExceptionHandler>`; `app.UseRateLimiter()` **antes** de `UseAuthentication`; `/health/live` con `.DisableRateLimiting()` |
| `Mail.Api/appsettings.json` | modificar | Secciones `Limits` (`MaxAttachmentMB: 15`, `MaxIdempotencyKeyLength: 200`), `Attachments` (`Path: "attachments"`), `RateLimit` (`PerIpPerMinute: 600`) |
| `Mail.Test/Emails/RecipientMergerTests.cs` | crear | Unit tests del merge (ver Aceptación) |
| `Mail.Test/Emails/TemplateRendererTests.cs` | crear | Unit tests del render |
| `Mail.Test/Db/LocalDbFixture.cs` | crear | Crea una base `MailTest_{guid}` en LocalDB con `Database.MigrateAsync()`, siembra `ApiClient` y plantillas, la borra al final. Si LocalDB no responde → los tests con BD llaman `Assert.Skip` |
| `Mail.Test/Db/DbApiFactory.cs` | crear | `TestApiFactory` con la cadena de conexión de la fixture y `Attachments:Path` en una carpeta temporal |
| `Mail.Test/Emails/EmailsEnqueueTests.cs` | crear | POST: 202/200, concurrencia, plantilla + body, multipart vs base64, validaciones |
| `Mail.Test/Emails/EmailsQueryTests.cs` | crear | GET por id, búsqueda, aislamiento por `SourceApp`, retry/cancel |
| `Mail.Test/Http/RateLimitTests.cs` | crear | Superar el límite → 429 `RATE_LIMITED`; `/health/live` no se limita |
| `docs/servicio-correo.md` | modificar | §3: tabla de códigos de correo, forma de `GET /v1/emails` (parámetros, paginación, `EmailSummary`), multipart, visibilidad por `SourceApp`, 429. §7: `Limits:MaxIdempotencyKeyLength`, `RateLimit:PerIpPerMinute`. §11: deuda "búsqueda por `metadata` sin índice" |
| `docs/context/architecture-context.md` | modificar | "Dónde va cada cosa": `Emails/` casos de uso y contratos de `/v1/emails`; `Storage/` almacenamiento de adjuntos. Tests con BD: LocalDB vía `LocalDbFixture` |

## Contratos

**Estructura y capas**
- `Controllers/EmailsController` → `Emails/IEmailService` → `Data/MailDbContext` y `Storage/IAttachmentStore`.
- `Emails/` no referencia `Controllers/` ni `Microsoft.AspNetCore.Mvc`. Recibe datos ya leídos del request (incluidos los archivos multipart como `IncomingFile`).
- Identidad del llamador: el controller arma `EmailCaller` desde los claims de ES-2 (`ApiKeyDefaults.SourceAppClaim`, `ApiClientIdClaim`, `PermissionClaim`).

**Endpoints (`EmailsController`, `[Route("v1/emails")]`, `[Authorize(Policy = ApiKeyDefaults.SendPolicy)]`)**
| Verbo y ruta | Entrada | Respuesta |
|---|---|---|
| `POST /v1/emails` · `[Consumes("application/json")]` | header `Idempotency-Key`, cuerpo `SendEmailRequest` | `202` `EmailAcceptedResponse` + `Location: /v1/emails/{id}` · `200` `EmailStatusResponse` si la key ya existía |
| `POST /v1/emails` · `[Consumes("multipart/form-data")]` | header `Idempotency-Key`, parte `email` (JSON de `SendEmailRequest`, sin `contentBase64`) y una parte de archivo por adjunto | igual que JSON |
| `GET /v1/emails/{id:guid}` | — | `200` `EmailStatusResponse` · `404` si no existe o es de otra `SourceApp` |
| `GET /v1/emails` | `EmailSearchQuery` + `metadata.{clave}={valor}` | `200` `EmailSearchResponse` |
| `POST /v1/emails/{id:guid}/retry` | — | `200` `EmailStatusResponse` · `409` si no está `Failed` · `404` |
| `POST /v1/emails/{id:guid}/cancel` | — | `200` `EmailStatusResponse` · `409` si no está `Queued` · `404` |

**DTOs de entrada**
```csharp
public sealed record SendEmailRequest(
    IReadOnlyList<string>? To, IReadOnlyList<string>? Cc, IReadOnlyList<string>? Bcc,
    string? Subject, EmailBodyRequest? Body, EmailTemplateRequest? Template,
    IReadOnlyList<EmailAttachmentRequest>? Attachments,
    string? Priority,          // "high" | "normal" (default) | "low"
    string? Layout,            // "corporativo" (default) | "ninguno"
    string? Signature, bool Sensitive,
    Dictionary<string, JsonElement>? Metadata);

public sealed record EmailBodyRequest(string? Html);
public sealed record EmailTemplateRequest(string? Key, int? LegacyId, Dictionary<string, string?>? Data);
public sealed record EmailAttachmentRequest(
    string? FileName, string? ContentType, string? ContentBase64,
    string? RenderId, bool Inline, string? ContentId);
```
- Cada elemento de `To/Cc/Bcc` puede traer varias direcciones separadas por `;` o `,` (igual que `MailAddressParser`).
- `Metadata`: objeto plano. Valores `string`, número o `bool`; se guarda serializado (`JsonSerializer`) y debe medir ≤ 4000 caracteres. Clave `^[A-Za-z0-9_]{1,50}$`. Otro caso → `400 VALIDATION_FAILED` con detalle.

**DTOs de salida**
```csharp
public sealed record EmailAcceptedResponse(Guid Id, string Status);              // Status = "Queued"
public sealed record EmailStatusResponse(
    Guid Id, string Status, string SourceApp, DateTime CreatedAt, DateTime? SentAt, int Attempts,
    IReadOnlyList<string> SentTo, IReadOnlyList<string> InvalidAddresses, IReadOnlyList<string> FailedRecipients,
    EmailLastError? LastError, EmailTestMode TestMode);
public sealed record EmailLastError(string Code, string? Message);
public sealed record EmailTestMode(bool Active);
public sealed record EmailSummary(Guid Id, string Status, string SourceApp, string Subject, DateTime CreatedAt, DateTime? SentAt, JsonElement? Metadata);
public sealed record EmailSearchResponse(IReadOnlyList<EmailSummary> Items, int Page, int PageSize, int Total);
```
- `Status` es el nombre del enum (`"Queued"`, `"Sent"`, …), como en servicio-correo §3.
- Fechas en UTC (`DateTimeKind.Utc` al proyectar: `DateTime.SpecifyKind`), para que el JSON lleve `Z`.
- `SentTo` = destinatarios `Sent`; `InvalidAddresses` = `Invalid`; `FailedRecipients` = `Rejected`.
- **Ninguna respuesta devuelve el cuerpo ni el asunto renderizado de un correo `Sensitive`.** `EmailStatusResponse` no tiene cuerpo. `EmailSummary.Subject` de un correo `Sensitive` es `"(confidencial)"`.

**`EmailSearchQuery`** (`[FromQuery]`)
```csharp
public sealed record EmailSearchQuery(string? SourceApp, string? Status, DateTime? From, DateTime? To, int Page = 1, int PageSize = 50);
```
- `PageSize` 1–100; `Page` ≥ 1; `Status` debe ser un `EmailStatus` válido. Si no → `400 VALIDATION_FAILED`.
- `From`/`To` filtran por `CreatedAt` (`>= From`, `< To`). Sin `From` → últimos 30 días (protege la búsqueda por metadata, que no tiene índice).
- `metadata.{clave}={valor}`: el controller los lee de `Request.Query` (prefijo `metadata.`, máximo 5, clave con el mismo patrón). Filtro `MailDbContext.JsonValue(e.Metadata, "$." + clave) == valor`.
- Orden `CreatedAt DESC, EmailId`. `Total` con `CountAsync` sobre el mismo filtro.

**Visibilidad (`EmailCaller`)**
```csharp
public sealed record EmailCaller(int ApiClientId, string SourceApp, bool IsAdmin);
```
- Sin `admin`: todas las consultas filtran `SourceApp == caller.SourceApp`. Un `id` de otra app → `404 NOT_FOUND`, no 403, para no revelar que existe. En la búsqueda, `sourceApp` distinto del propio → `403 AUTH_FORBIDDEN`.
- Con `admin`: `sourceApp` opcional; sin él ve todas.

**`IEmailService`**
```csharp
public interface IEmailService
{
    Task<EnqueueResult> EnqueueAsync(EmailCaller caller, string idempotencyKey, SendEmailRequest request,
        IReadOnlyList<IncomingFile> files, string? correlationId, CancellationToken ct);
    Task<EmailStatusResponse?> GetAsync(EmailCaller caller, Guid id, CancellationToken ct);
    Task<EmailSearchResponse> SearchAsync(EmailCaller caller, EmailSearchQuery query,
        IReadOnlyDictionary<string, string> metadataFilters, CancellationToken ct);
    Task<EmailStatusResponse?> RetryAsync(EmailCaller caller, Guid id, CancellationToken ct);   // null = no existe/no visible
    Task<EmailStatusResponse?> CancelAsync(EmailCaller caller, Guid id, CancellationToken ct);
}

public sealed record EnqueueResult(bool Created, Guid Id, EmailStatusResponse? Existing); // Created=false → Existing != null
public sealed record IncomingFile(string FileName, string ContentType, long Length, Func<Stream> OpenReadStream);
```

**Encolado (`EnqueueAsync`), en este orden**
1. `Idempotency-Key` vacía → `400 IDEMPOTENCY_KEY_REQUIRED`. Más larga que `Limits:MaxIdempotencyKeyLength` (200) → `400 VALIDATION_FAILED`.
2. Si ya existe `(caller.SourceApp, key)` → devolver `Created=false` con su estado. No se valida el resto del pedido: el primer pedido manda.
3. Plantilla: `Key` y `LegacyId` juntos → `400 VALIDATION_FAILED`. Buscar `EmailTemplate` `Active` por `Key` o `LegacyTemplateId`. Si no hay → `400 TEMPLATE_NOT_FOUND`.
4. Destinatarios con `RecipientMerger` (pedido + `DefaultTo/Cc/Bcc` de la plantilla):
   - ninguno de entrada → `400 EMAIL_NO_RECIPIENTS`;
   - ninguno válido → `400 EMAIL_NO_VALID_RECIPIENTS`, con extensión `invalidAddresses`.
5. Asunto: el de la plantilla si no es null ni vacío, si no el del pedido. Vacío → `400 EMAIL_SUBJECT_REQUIRED`. Más de 400 caracteres o con `\r`/`\n` (también tras renderizar) → `400 VALIDATION_FAILED` (evita inyectar headers SMTP). Se le aplica también `TemplateRenderer` cuando hay plantilla.
6. Cuerpo: `Body.Html` si viene; si no, `TemplateRenderer.Render(template.Html, data)`. Sin ninguno → `400 EMAIL_BODY_REQUIRED`. Datos faltantes → `400 TEMPLATE_DATA_MISSING` con extensión `missingKeys`.
7. `Priority` / `Layout` inválidos → `400 VALIDATION_FAILED`.
8. Adjuntos:
   - cada uno con **exactamente una** fuente:
     - JSON: `ContentBase64` o `RenderId`;
     - multipart: un archivo cuyo nombre coincide con `FileName`;
   - en multipart, un archivo que no figura en `attachments` se agrega como adjunto con su nombre y tipo, y `ContentBase64` no se admite;
   - base64 inválido, ninguna o dos fuentes, `Inline` sin `ContentId`, `FileName` vacío o > 260, `RenderId` fuera de `^[A-Za-z0-9_-]{1,100}$` → `400 EMAIL_ATTACHMENT_INVALID` (que el reporte sea de la misma `SourceApp` se comprueba en ES-5 al resolverlo);
   - `ContentType` por defecto: `application/pdf` si el nombre termina en `.pdf`, si no `application/octet-stream`;
   - suma de bytes (base64 decodificado + archivos) > `Limits:MaxAttachmentMB` → `400 EMAIL_ATTACHMENT_TOO_LARGE`. Los `RenderId` no cuentan: se guardan como `StorageKind.Report`, `StorageRef = renderId`, sin tamaño, y los resuelve ES-5.
9. Guardar los adjuntos con `IAttachmentStore.SaveAsync` → `StorageKind.Disk`, `StorageRef` relativo, `SizeBytes`.
10. Insertar `EmailMessage`:
    - `Status=Queued`, `NextAttemptAt` = ahora UTC;
    - `CorrelationId`, `ApiClientId`, `SourceApp` del caller;
    - `TemplateId`, `Metadata`, `Sensitive`, `Layout`, `Signature` tal cual;
    - `FromAddress`/`FromName` en null: los resuelve ES-4 desde `ApiClient`.
    Junto con el mensaje: `EmailRecipient` válidos `Pending` e inválidos `Invalid` (dirección cortada a 320) y `EmailAttachment`. Un solo `SaveChangesAsync`.
11. **Carrera:** `DbUpdateException` cuya `InnerException` es `SqlException` con `Number` 2601 o 2627 → borrar los adjuntos guardados en el paso 9 (`IAttachmentStore.DeleteAsync`), limpiar el `ChangeTracker`, leer el existente y devolver `Created=false`. Cualquier otra excepción también borra los adjuntos y se relanza.

**`RecipientMerger`**
```csharp
public static class RecipientMerger
{
    public static RecipientSet Merge(
        IEnumerable<string>? to, IEnumerable<string>? cc, IEnumerable<string>? bcc,
        string? templateTo, string? templateCc, string? templateBcc);
}
public sealed record RecipientSet(
    IReadOnlyList<(string Address, RecipientKind Kind)> Valid, IReadOnlyList<string> Invalid, bool AnyInput);
```
- Separar cada entrada por `;` y `,`, `Trim`, descartar vacíos.
- Válida si `MailAddress.TryCreate(x, out var a)` y `a.Address == x`, es decir sin nombre para mostrar, y largo ≤ 320.
- Orden: To (pedido, plantilla) → Cc (pedido, plantilla) → Bcc (pedido, plantilla). Una dirección ya vista en cualquier tipo no se repite. Comparación sin distinguir mayúsculas; se conserva la primera escritura.
- `Invalid` sin repetidos.

**`TemplateRenderer`**
```csharp
public static class TemplateRenderer
{
    // Reemplaza {{CLAVE}} (regex \{\{\s*([A-Za-z0-9_]+)\s*\}\}). Valor = HtmlEncoder.Default.Encode(data[clave]).
    // Claves sin dato (o con dato null) → MailApiException 400 TEMPLATE_DATA_MISSING con "missingKeys": [..].
    public static string Render(string template, IReadOnlyDictionary<string, string?>? data, bool htmlEncode = true);
}
```
- En el asunto: `htmlEncode: false`.
- Búsqueda de clave sin distinguir mayúsculas (`StringComparer.OrdinalIgnoreCase`).
- La regex se declara con `[GeneratedRegex]`.

**Retry / Cancel**
- Atómicos con `ExecuteUpdateAsync` sobre `EmailId == id && Status == X`, más el filtro de visibilidad:
  - retry: `Failed` → `Queued`, `Attempts = 0`, `NextAttemptAt` = ahora, `LastErrorCode`/`LastErrorMessage` en null;
  - cancel: `Queued` → `Cancelled`.
- Si se actualizan 0 filas: si el correo no existe o no es visible → `null` (404); si existe → `409 EMAIL_INVALID_STATE`, con extensión `status` = estado actual.

**`EmailCodes`**
```csharp
public static class EmailCodes
{
    public const string IdempotencyKeyRequired  = "IDEMPOTENCY_KEY_REQUIRED";   // 400
    public const string NoRecipients            = "EMAIL_NO_RECIPIENTS";        // 400
    public const string NoValidRecipients       = "EMAIL_NO_VALID_RECIPIENTS";  // 400
    public const string SubjectRequired         = "EMAIL_SUBJECT_REQUIRED";     // 400
    public const string BodyRequired            = "EMAIL_BODY_REQUIRED";        // 400
    public const string AttachmentInvalid       = "EMAIL_ATTACHMENT_INVALID";   // 400
    public const string AttachmentTooLarge      = "EMAIL_ATTACHMENT_TOO_LARGE"; // 400
    public const string TemplateNotFound        = "TEMPLATE_NOT_FOUND";         // 400
    public const string TemplateDataMissing     = "TEMPLATE_DATA_MISSING";      // 400
}
```

**`MailApiException` / `MailApiExceptionHandler`**
```csharp
public sealed class MailApiException(int status, string code, string title, IReadOnlyDictionary<string, object?>? extensions = null)
    : Exception(title) { public int Status { get; } … public string Code { get; } … }
```
- El handler implementa `IExceptionHandler`. Solo maneja `MailApiException`; devuelve `false` para cualquier otra, que sigue al 500 genérico de ES-2.
- Escribe con `IProblemDetailsService.WriteAsync`: `Status`, `Title`, `Extensions["code"]` y las extensiones extra. El `correlationId` lo agrega `CustomizeProblemDetails`.
- La excepción no se registra como error: es una respuesta esperada. A lo sumo, un `LogDebug` con `code`.

**`IAttachmentStore` / `DiskAttachmentStore`**
```csharp
public interface IAttachmentStore
{
    Task<StoredAttachment> SaveAsync(Guid batchId, int index, string fileName, Stream content, CancellationToken ct);
    Task DeleteAsync(string storageRef, CancellationToken ct);
}
public sealed record StoredAttachment(string StorageRef, long SizeBytes);
```
- Ruta: `{Attachments:Path}/{yyyy}/{MM}/{batchId:N}/{index:D2}-{nombre saneado}`. Una ruta relativa se toma desde `AppContext.BaseDirectory`.
- `StorageRef` es la ruta relativa a `Attachments:Path`, con `/`.
- `batchId` es un `Guid` nuevo por pedido: el `EmailId` lo genera la BD.
- Nombre saneado: `Path.GetFileName` + reemplazo de `Path.GetInvalidFileNameChars()` por `_`, máximo 100 caracteres. Nunca usar el nombre del cliente como ruta: evita path traversal.
- `DeleteAsync` ignora un archivo inexistente.

**Límites del request (`EmailsSetup`)**
- `FormOptions.MultipartBodyLengthLimit` = `MaxAttachmentMB` + 2 MB.
- Request JSON: `[RequestSizeLimit]` en la acción JSON = `MaxAttachmentMB × 1.4 + 2 MB`, por el overhead del base64. Se calcula con `IConfiguration` en `EmailsSetup` y se aplica con una convención o con `IRequestSizeLimitMetadata`. Si el atributo no acepta valor dinámico, usar `KestrelServerOptions.Limits.MaxRequestBodySize` con ese valor para todo el servidor y anotarlo.
- Multipart: el controller rechaza `Content-Length` > `MaxAttachmentMB` + 2 MB antes de leer el form, y un `InvalidDataException` de `ReadFormAsync` (sin `Content-Length`), con `400 EMAIL_ATTACHMENT_TOO_LARGE`. La acción lleva `[DisableFormValueBinding]` (`Http/DisableFormValueBindingAttribute.cs`) para que MVC no lea el form antes.
- Exceder el límite de Kestrel → 413. Se acepta sin `code` propio: el mapeo da `HTTP_413`.

**Rate limit (`RateLimitSetup`)**
- `AddRateLimiter`:
  - `GlobalLimiter` = `PartitionedRateLimiter.Create<HttpContext,string>` por `RemoteIpAddress?.ToString() ?? "unknown"`;
  - `FixedWindowRateLimiter` con `PermitLimit = RateLimit:PerIpPerMinute` (600), ventana de 1 min, `QueueLimit = 0`;
  - `PerIpPerMinute` ≤ 0 → sin límite (`GetNoLimiter`).
- `RejectionStatusCode = 429`. `OnRejected` escribe problem+json con `code = RATE_LIMITED` y header `Retry-After: 60`.
- `app.UseRateLimiter()` **antes** de `UseAuthentication`: si va después de `UseAuthorization`, la política de respaldo responde 401 antes de contar el pedido y el barrido de keys no se frena. Test `KeysInvalidas_TambienCuentan_BarridoFrenadoCon429`.

**`MailDbContext.JsonValue`**
```csharp
public static string? JsonValue(string? json, string path) => throw new NotSupportedException();
// OnModelCreating:
modelBuilder.HasDbFunction(typeof(MailDbContext).GetMethod(nameof(JsonValue), [typeof(string), typeof(string)])!)
    .HasTranslation(args => new SqlFunctionExpression("JSON_VALUE", args, nullable: true,
        argumentsPropagateNullability: [true, false], typeof(string), null));
```
- `path` va como parámetro: SQL Server ≥ 2017 lo admite (LocalDB de desarrollo: 2019).
- El snapshot de migraciones no cambia: correr `dotnet ef migrations has-pending-model-changes` y confirmar que dice que no hay cambios.

**Tests con BD (`LocalDbFixture`)**
- Conexión: variable `MAIL_TEST_SQL`; por defecto `Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true;Database=MailTest_{guid:N}`.
- `InitializeAsync`:
  - `MigrateAsync()`;
  - sembrar `ApiClient` con `SET IDENTITY_INSERT mail.ApiClient ON` e ids 1, 2 y 3. Deben coincidir con `TestApiFactory.Store`:
    - 1 y 2 → `tareas-programadas`, send;
    - 3 → `solo-lectura`, sin send;
  - agregar el id 4, `portal-clientes` con send, y el id 5, `datainsight` con send + admin;
  - agregar al store sus keys `KeyPortal = "key-portal"` y `KeyAdmin = "key-admin"` en `DbApiFactory`, no en `TestApiFactory`;
  - sembrar las plantillas:
    - `estado-cuenta` (`LegacyTemplateId=12`, `Subject="Estado {{MES}}"`, `Html="<p>Hola {{NOMBRE}}</p>"`, `DefaultCc="copia@dominio.com"`);
    - `inactiva` (`Active=false`).
- `DisposeAsync`: `EnsureDeletedAsync()`.
- LocalDB no disponible → `Available=false`, y cada test con BD empieza con `Assert.SkipUnless(fixture.Available, "LocalDB no disponible")`.
- Colección xUnit `[CollectionDefinition("db")]` para compartir la base. Cada test usa su propia `Idempotency-Key` (Guid), así que no hace falta limpiar entre tests.

## ⚠️ Impacto
- **Seguridad / aislamiento:**
  - toda consulta filtra por `SourceApp` salvo `admin`;
  - un id ajeno responde 404;
  - tests explícitos de que `portal-clientes` no ve, reintenta ni cancela correos de `tareas-programadas`.
- **Cuerpo sensible:** nunca se loguea el request (`UseSerilogRequestLogging` no incluye cuerpo; no agregar logs con `request`, `Body` ni `Subject`). `EmailSummary.Subject` se oculta. El borrado del cuerpo al quedar `Sent` es de ES-4.
- **Path traversal:** el nombre de archivo del cliente nunca forma la ruta sin sanear. Test con `FileName = "..\\..\\x.txt"` → se guarda dentro de `Attachments:Path`.
- **Idempotencia:**
  - el índice único `UQ_EmailMessage_SourceApp_IdempotencyKey` puede fallar con 2601 (EF) o 2627 (script SQL): capturar ambos;
  - test de concurrencia: 5 `POST` en paralelo con la misma key → un 202, el resto 200 y un solo registro.
- **Adjuntos huérfanos:** si falla el insert, se borran los archivos ya escritos. Si se cae el proceso entre el disco y la BD quedan huérfanos: lo limpia el job de ES-6 (anotar en deuda).
- **Búsqueda por metadata sin índice:** `JSON_VALUE` sobre `nvarchar(max)` es un scan acotado por `SourceApp` + rango de fechas (default 30 días) y `IX_EmailMessage_SourceApp_CreatedAt`. Anotar en deuda la columna calculada indexada si hace falta.
- **Rate limit por IP:**
  - si el servicio queda detrás de un proxy, todas las llamadas comparten IP: hoy corre como servicio de Windows sin proxy;
  - anotar en servicio-correo §7 que con proxy hay que configurar `ForwardedHeaders`;
  - `MaxPerMinute` por `ApiClient` es throttling de envío SMTP (ES-4), no de este límite.
- **Alcance adelantado de ES-5:**
  - `TemplateRenderer` y `IAttachmentStore`/`DiskAttachmentStore`: sin ellos, una plantilla sin `body` y los adjuntos subidos no tienen dónde guardarse (no hay columna para `template.data` ni para bytes);
  - quedan en ES-5: `layout`/`signature` (se guardan, no se aplican), adjuntos inline (se guardan, no se usan), resolución de `renderId` y `IReportFileSource`;
  - actualizar ES-5 en el sprint al cerrar este issue (lo hace `/flow:end-task`, no el implementador).
- **503 por BD caída:** es de ES-6. Aquí un error de BD da 500 `INTERNAL_ERROR`.
- **Tests con BD:**
  - requieren LocalDB (instalado en el equipo de desarrollo);
  - sin LocalDB se saltan, no fallan, así que `dotnet test` en un equipo sin LocalDB pasa con tests omitidos;
  - `flow verify` corre en este equipo.
- **Analizadores (`TreatWarningsAsErrors`):** clases `sealed`, `ConfigureAwait(false)` donde lo pida el analizador, `LoggerMessage` (CA1848), `CultureInfo.InvariantCulture` (CA1305), regex con `[GeneratedRegex]`. Sin supresiones en bloque.

## Restricciones
- No cruzar capas:
  - `Emails/` no usa tipos MVC (`IFormFile`, `ActionResult`) ni `HttpContext`;
  - `Controllers/` no usa `MailDbContext`;
  - `Storage/` no conoce `Domain/`.
- No tocar `Domain/`, `Data/Configurations/` ni `Data/Migrations/`: no hay cambios de esquema. `MailDbContext.cs` solo recibe la función `JsonValue`.
- No modificar `Security/` ni el comportamiento de ES-2.
- Sin paquetes nuevos: rate limit y `HtmlEncoder` vienen en el framework.
- No modificar archivos fuera de la tabla.

## Aceptación
- [ ] `dotnet build Mail.Services.slnx -c Release` sin advertencias; `dotnet test` en verde (con LocalDB, sin tests omitidos).
- [ ] `dotnet ef migrations has-pending-model-changes --project Mail.Api` → sin cambios.
- [ ] `RecipientMergerTests`:
  - suma de pedido + plantilla;
  - una dirección en To y CC queda solo en To, sin distinguir mayúsculas;
  - entradas separadas por `;` y `,`;
  - las inválidas van a `Invalid` sin repetir;
  - `"Juan <j@x.com>"` es inválida.
- [ ] `TemplateRendererTests`:
  - reemplaza `{{ NOMBRE }}` sin distinguir mayúsculas;
  - codifica `<script>` en el cuerpo y no en el asunto;
  - las claves faltantes salen en `missingKeys`.
- [ ] `EmailsEnqueueTests` (LocalDB):
  - JSON nuevo → 202 `{id, status:"Queued"}` + `Location`, y en BD `Queued` con destinatarios `Pending`;
  - misma key → 200 con el mismo `id`;
  - 5 concurrentes con la misma key → 1 registro;
  - la misma key desde otra `SourceApp` crea otro correo;
  - `template.key` + `body`: CC de la plantilla sumado, asunto de la plantilla renderizado ("Estado Noviembre"), cuerpo del pedido;
  - `template.legacyId=12` sin `body`: cuerpo renderizado con `NOMBRE` codificado;
  - sin `NOMBRE` → 400 `TEMPLATE_DATA_MISSING`;
  - plantilla inexistente o `inactiva` → 400 `TEMPLATE_NOT_FOUND`;
  - direcciones mixtas → 202 y `GET` muestra `invalidAddresses`; todas inválidas → 400 `EMAIL_NO_VALID_RECIPIENTS`; sin destinatarios → 400 `EMAIL_NO_RECIPIENTS`;
  - sin `Idempotency-Key` → 400 `IDEMPOTENCY_KEY_REQUIRED`;
  - adjunto que supera `Limits:MaxAttachmentMB` (test con `UseSetting("Limits:MaxAttachmentMB","1")`) → 400 `EMAIL_ATTACHMENT_TOO_LARGE`;
  - base64 inválido → 400 `EMAIL_ATTACHMENT_INVALID`;
  - el mismo archivo por multipart y por base64 → mismas filas `EmailAttachment` (nombre, tipo, tamaño) y mismo contenido en disco;
  - `FileName` con `..\` → archivo dentro de `Attachments:Path`.
- [ ] `EmailsQueryTests` (LocalDB):
  - `GET /{id}` propio → 200 sin cuerpo; de otra app → 404; con key `admin` → 200;
  - búsqueda por `status`, rango de fechas y `metadata.taskCode=57` con paginación (`pageSize=2` → `total` correcto, 2 items);
  - `sourceApp` ajeno sin admin → 403;
  - un correo `sensitive` muestra el asunto `"(confidencial)"`;
  - `cancel` de un `Queued` → 200 `Cancelled`, y un segundo `cancel` → 409 `EMAIL_INVALID_STATE`;
  - `retry` de un `Queued` → 409, de un `Failed` (marcado por SQL en el test) → 200 `Queued`;
  - retry/cancel de otra app → 404.
- [ ] `RateLimitTests`: con `RateLimit:PerIpPerMinute=3`, el 4.º pedido → 429 problem+json `RATE_LIMITED` con `Retry-After`; `/health/live` sigue 200.
- [ ] Manual: en Scalar (Development) con la key `dev-local` y `Test_DataInsight`, `POST /v1/emails` → 202 y la fila aparece en `mail.EmailMessage` como `Queued`.

## Links
- [[SPRINT-01]]
- [[ES-2]] ← depende de (API key, problem+json)
- [[ES-4]] ← consume la cola (`Queued`), resuelve remitente, borra el cuerpo `sensitive`
- [[ES-5]] ← layout, inline, `renderId` (aquí solo se guardan)
- [[ES-6]] ← 503 por BD caída, limpieza de adjuntos huérfanos
