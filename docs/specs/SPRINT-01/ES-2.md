# Spec — ES-2: Fase 2 — Base de la API (logging, correlación, API key, errores, OpenAPI)

**Tipo:** código · **Impacto:** alto · **Ejecutor:** implement
**Depende de:** ES-1 — entidad `ApiClient` y `MailDbContext` (esquema `mail`)

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
La API gana la base común de todos los endpoints, sin enviar correos todavía:
- logs estructurados (Serilog → Seq + archivo rotado);
- `X-Correlation-Id` en cada pedido y respuesta;
- autenticación por `X-Api-Key` (hash SHA-256 contra `mail.ApiClient`) con permisos `send` / `admin`;
- errores en problem+json (RFC 7807) con `code` y `correlationId`;
- OpenAPI + interfaz Scalar (`/scalar`) solo en Development;
- arranque como servicio de Windows.

Se agrega `GET /v1/whoami` (permiso `send`): devuelve la `SourceApp` de la key. Sirve a los consumidores para probar su key y a los tests para cubrir 401/403.

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `Mail.Api/Mail.Api.csproj` | modificar | `PackageReference` (sin `Version`) a: `Serilog.AspNetCore`, `Serilog.Sinks.Seq`, `Serilog.Sinks.File`, `Serilog.Enrichers.Environment`, `Microsoft.AspNetCore.OpenApi`, `Scalar.AspNetCore`, `Microsoft.Extensions.Hosting.WindowsServices` |
| `Directory.Packages.props` | modificar | Grupo `<!-- Base de la API (Fase 2) -->`: `Serilog.AspNetCore` 10.0.0 · `Serilog.Sinks.Seq` 9.2.0 · `Serilog.Sinks.File` 7.0.0 · `Serilog.Enrichers.Environment` 3.0.1 · `Microsoft.AspNetCore.OpenApi` 10.0.15 · `Scalar.AspNetCore` 2.18.0 · `Microsoft.Extensions.Hosting.WindowsServices` 10.0.15 (todas en la caché local) |
| `Mail.Api/Logging/SerilogSetup.cs` | crear | `static class SerilogSetup` con `AddMailSerilog(this WebApplicationBuilder)` (ver Contratos) |
| `Mail.Api/Http/CorrelationIdMiddleware.cs` | crear | Lee/genera `X-Correlation-Id`, lo devuelve, lo guarda en `HttpContext.Items` y lo empuja a `LogContext` |
| `Mail.Api/Http/ErrorCodes.cs` | crear | Constantes de códigos de error estables (ver Contratos) |
| `Mail.Api/Http/ProblemDetailsSetup.cs` | crear | `AddMailProblemDetails(this IServiceCollection)`: `AddProblemDetails` + `CustomizeProblemDetails` que agrega `code`, `correlationId` y `type` |
| `Mail.Api/Security/ApiKeyDefaults.cs` | crear | Constantes: esquema, header, claims, políticas (ver Contratos) |
| `Mail.Api/Security/ApiKeyHasher.cs` | crear | `static byte[] Hash(string key)` = SHA-256 de los bytes UTF-8 |
| `Mail.Api/Security/IApiClientStore.cs` | crear | Abstracción de búsqueda de clientes por hash (los tests la reemplazan; sin BD) |
| `Mail.Api/Data/ApiClientStore.cs` | crear | Implementación EF de `IApiClientStore` con caché en memoria de 60 s |
| `Mail.Api/Security/ApiKeyAuthenticationHandler.cs` | crear | `AuthenticationHandler<AuthenticationSchemeOptions>`: valida la key, arma claims, responde 401/403 en problem+json |
| `Mail.Api/Security/SecuritySetup.cs` | crear | `AddMailApiKeyAuth(this IServiceCollection)`: esquema, políticas `send` / `admin`, política de respaldo (todo autenticado). `IApiClientStore` se registra en `Program.cs` junto al `DbContext` (Security no depende de Data) |
| `Mail.Api/Http/SourceAppLogMiddleware.cs` | crear | Después de autenticar, empuja `SourceApp` a `LogContext` (estándar §4) |
| `Mail.Api/Controllers/WhoAmIController.cs` | crear | `GET /v1/whoami`, política `send` → `{ "sourceApp": "…", "permissions": ["send", …] }` |
| `Mail.Api/Program.cs` | modificar | Cablear todo en el orden de Contratos; `/health/live` con `.AllowAnonymous()` |
| `Mail.Api/appsettings.json` | modificar | Secciones `Serilog` (niveles mínimos), `Seq` (`ServerUrl`, `ApiKey` vacíos), `Logging:File` (ruta y retención); quitar la sección `Logging:LogLevel` (Serilog la reemplaza) |
| `Mail.Api/appsettings.Development.json` | modificar | `Serilog:MinimumLevel:Default` = `Debug`; quitar `Logging` |
| `Mail.Test/TestApiFactory.cs` | crear | `WebApplicationFactory<Program>` que reemplaza `IApiClientStore` por `FakeApiClientStore`, desactiva Seq y archivo |
| `Mail.Test/FakeApiClientStore.cs` | crear | Store en memoria con clientes de prueba; opción de lanzar excepción |
| `Mail.Test/Http/CorrelationIdTests.cs` | crear | Tests de correlación (ver Aceptación) |
| `Mail.Test/Security/ApiKeyAuthTests.cs` | crear | Tests de autenticación y permisos |
| `Mail.Test/Http/ProblemDetailsTests.cs` | crear | Error no controlado → 500 problem+json; `/scalar` según entorno |
| `Mail.Test/SmokeTests.cs` | modificar | Usar `TestApiFactory` en lugar de `WebApplicationFactory<Program>` (sin Seq ni BD) |
| `docs/servicio-correo.md` | modificar | §3: tabla de códigos genéricos (`AUTH_INVALID_KEY`, `AUTH_FORBIDDEN`, `NOT_FOUND`, `VALIDATION_FAILED`, `INTERNAL_ERROR`) y `GET /v1/whoami`. §7: claves `Seq:*`, `Logging:File:*`, `Scalar:ApiKey` (solo Development); §5/§11: el contrato se ve en `/scalar` (el estándar dice `/swagger`: anotar en deuda conocida como desviación menor); subsección "Alta de una API key" (ver Contratos) |
| `docs/context/architecture-context.md` | modificar | "Dónde va cada cosa": `Domain/` entidades, `Data/` EF + stores, `Http/` middleware y errores, `Security/` API key, `Logging/` Serilog, `Controllers/` endpoints `/v1` |

## Contratos

**Orden del pipeline en `Program.cs`** (importa):
```csharp
builder.AddMailSerilog();
builder.Services.AddWindowsService(o => o.ServiceName = "csd-mail");
builder.Services.AddControllers();
builder.Services.AddMailProblemDetails();
builder.Services.AddMailApiKeyAuth();
builder.Services.AddOpenApi(); // + transformer que declara el esquema apiKey (header X-Api-Key)
builder.Services.AddDbContext<MailDbContext>(...); // sin cambios
builder.Services.AddScoped<IApiClientStore, ApiClientStore>();

app.UseMiddleware<CorrelationIdMiddleware>();   // primero: todo lo demás ya tiene correlationId
app.UseSerilogRequestLogging();
app.UseExceptionHandler();                       // problem+json, sin detalles internos
app.UseStatusCodePages();                        // 404/405 vacíos → problem+json
app.UseHttpsRedirection();
app.UseAuthentication();
app.UseMiddleware<SourceAppLogMiddleware>();
app.UseAuthorization();
if (app.Environment.IsDevelopment())   // Staging y Production no exponen el contrato
{
    app.MapOpenApi().AllowAnonymous();                          // /openapi/v1.json
    app.MapScalarApiReference(o => { /* ver "Scalar" */ }).AllowAnonymous(); // /scalar
}
app.MapControllers();
app.MapGet("/health/live", ...).AllowAnonymous();
```

**Serilog (`AddMailSerilog`)**
- `builder.Services.AddSerilog((sp, cfg) => …)` con `ReadFrom.Configuration(configuration)` solo para niveles mínimos.
- Enriquecedores: `FromLogContext`, `WithMachineName`.
- Propiedades: `Service` = `"csd-mail"`, `ServiceVersion` = `AssemblyInformationalVersion` de `Mail.Api` (sin el sufijo `+hash`), `Environment` = `builder.Environment.EnvironmentName`.
- Seq solo si `Seq:ServerUrl` no está vacío (`apiKey: Seq:ApiKey`, vacío → null).
- Archivo solo si `Logging:File:Path` no está vacío. Default `logs/csd-mail-.log`, `RollingInterval.Day`, `retainedFileCountLimit: Logging:File:RetainedDays` (default 30). Ruta relativa → relativa a `AppContext.BaseDirectory`.
- No usar `Log.Logger` global ni `CreateBootstrapLogger`: rompe con varias `WebApplicationFactory` en paralelo.

**Correlación**
- Header: `X-Correlation-Id`.
- Valor recibido válido si tiene 1–64 caracteres de `[A-Za-z0-9._:-]`. Si falta o no es válido, se genera `Guid.NewGuid().ToString("N")`.
- `HttpContext.Items["CorrelationId"]`; `HttpContext.TraceIdentifier` = el mismo valor; header de respuesta vía `Response.OnStarting`; `using (LogContext.PushProperty("CorrelationId", id))` alrededor de `next`.
- Helper `public static string? GetCorrelationId(this HttpContext)` en el mismo archivo.

**ErrorCodes**
```csharp
public static class ErrorCodes
{
    public const string AuthInvalidKey   = "AUTH_INVALID_KEY";   // 401: falta, no existe, inactiva o vencida
    public const string AuthForbidden    = "AUTH_FORBIDDEN";     // 403: key válida sin el permiso
    public const string NotFound         = "NOT_FOUND";          // 404
    public const string ValidationFailed = "VALIDATION_FAILED";  // 400 genérico de model binding
    public const string InternalError    = "INTERNAL_ERROR";     // 500
}
```

**Problem details (`CustomizeProblemDetails`)**
- `Extensions["correlationId"]` = `GetCorrelationId()`.
- `Extensions["code"]`: si ya viene (lo puso el handler de auth o un endpoint) se respeta. Si no, se toma del status: 400 → `VALIDATION_FAILED`, 401 → `AUTH_INVALID_KEY`, 403 → `AUTH_FORBIDDEN`, 404 → `NOT_FOUND`, 500 → `INTERNAL_ERROR`. Otros → `HTTP_{status}`.
- `Type` = `https://csd/errors/{code}`.
- Quitar `Extensions["traceId"]` (ya va `correlationId`) y nunca incluir `Detail` con mensajes de excepción en 500: el `title` es fijo, "Error interno del servicio".
- La excepción se registra en el log (`UseExceptionHandler` lo hace) con el `CorrelationId`.

**ApiKeyDefaults**
```csharp
public static class ApiKeyDefaults
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-Api-Key";
    public const string SourceAppClaim = "source_app";
    public const string ApiClientIdClaim = "api_client_id";
    public const string PermissionClaim = "permission";
    public const string SendPolicy = "send";   // claim permission=send (CanSend)
    public const string AdminPolicy = "admin"; // claim permission=admin (CanAdmin)
}
```

**IApiClientStore**
```csharp
public interface IApiClientStore
{
    /// Cliente activo y no vencido (ExpiresAt null o > UtcNow) con ese hash; null si no hay.
    Task<ApiClientIdentity?> FindActiveByKeyHashAsync(byte[] keyHash, CancellationToken ct);
}

public sealed record ApiClientIdentity(int ApiClientId, string SourceApp, bool CanSend, bool CanAdmin);
```
- `ApiClientStore`: `MailDbContext`, `AsNoTracking`, `Where(KeyHash == hash && Active && (ExpiresAt == null || ExpiresAt > now))`, proyección a `ApiClientIdentity`.
- `IMemoryCache`, clave `"apikey:" + Convert.ToHexString(hash)`, 60 s absolutos (o hasta `ExpiresAt` si vence antes), **solo resultados encontrados**. Una key desactivada deja de funcionar en ≤ 60 s.
- Registro scoped en `Program.cs`. `AddMemoryCache()` en `AddMailApiKeyAuth`.
- Rotación: son dos filas de `ApiClient` con la misma `SourceApp` y distinto `KeyHash`; no requiere lógica extra.

**ApiKeyAuthenticationHandler**
- Sin header o vacío → `AuthenticateResult.NoResult()`. La política de respaldo produce el 401.
- Con header → `ApiKeyHasher.Hash` → store. Si es null → `Fail("Invalid API key")`; nunca registrar ni devolver la key.
- Si encuentra el cliente → `ClaimsPrincipal` con `SourceAppClaim`, `ApiClientIdClaim`, `PermissionClaim` = `send` si `CanSend` y `admin` si `CanAdmin`, y `ClaimTypes.Name` = `SourceApp`.
- `HandleChallengeAsync` → 401 con `IProblemDetailsService.WriteAsync`, `code` = `AUTH_INVALID_KEY`, title "API key ausente o inválida".
- `HandleForbiddenAsync` → 403, `code` = `AUTH_FORBIDDEN`, title "La API key no tiene permiso para esta operación".

**Autorización (`AddMailApiKeyAuth`)**
- `AddAuthentication(ApiKeyDefaults.Scheme).AddScheme<…, ApiKeyAuthenticationHandler>(…)`.
- `AddAuthorizationBuilder()`:
  - `FallbackPolicy` = usuario autenticado;
  - `send` → `RequireClaim(PermissionClaim, "send")`;
  - `admin` → `RequireClaim(PermissionClaim, "admin")`.
- `/health/*`, `/openapi/*` y `/scalar` son anónimos, con `.AllowAnonymous()` en cada endpoint (`MapScalarApiReference` es un endpoint: sin `AllowAnonymous` la política de respaldo lo bloquea).

**WhoAmIController**
```csharp
[ApiController]
[Route("v1/whoami")]
[Authorize(Policy = ApiKeyDefaults.SendPolicy)]
public sealed class WhoAmIController : ControllerBase
{
    [HttpGet] public ActionResult<WhoAmIResponse> Get();  // sourceApp + permissions desde los claims
}
public sealed record WhoAmIResponse(string SourceApp, IReadOnlyList<string> Permissions);
```

**Scalar (solo en Development)**
- `MapScalarApiReference` con título "csd-mail v1", apuntando a `/openapi/v1.json` (valor por defecto).
- El transformer de OpenAPI declara el esquema de seguridad `ApiKey` (`type: apiKey`, `in: header`, `name: X-Api-Key`) y lo aplica a todas las operaciones.
- **Key de prueba precargada, solo en Development:**
  - si `app.Environment.IsDevelopment()` y `Scalar:ApiKey` no está vacío, se configura `AddPreferredSecuritySchemes("ApiKey")` y `AddApiKeyAuthentication("ApiKey", k => k.Value = …)`. Así Scalar manda la key sin escribirla en cada prueba;
  - el valor vive en user-secrets (`dotnet user-secrets set Scalar:ApiKey "<key>" --project Mail.Api`), nunca en `appsettings*.json`;
  - fuera de Development se ignora;
  - no es un bypass: la key debe existir en `mail.ApiClient` (fila `dev-local`) y pasa por la misma validación que cualquier otra.

**SourceAppLogMiddleware**
- Si `User.Identity.IsAuthenticated` → `LogContext.PushProperty("SourceApp", User.Identity.Name)` alrededor de `next` (`Name` = `SourceApp`; así `Http/` no depende de `Security/`).
- También agregar `SourceApp` al `IDiagnosticContext` de `UseSerilogRequestLogging` para que aparezca en el log del request.

**appsettings.json (agregar)**
```json
"Serilog": { "MinimumLevel": { "Default": "Information", "Override": { "Microsoft.AspNetCore": "Warning", "Microsoft.EntityFrameworkCore": "Warning" } } },
"Seq": { "ServerUrl": "", "ApiKey": "" },
"Scalar": { "ApiKey": "" },
"Logging": { "File": { "Path": "logs/csd-mail-.log", "RetainedDays": 30 } }
```

**Alta de una API key (doc en servicio-correo §7)**
- La key es un texto ASCII aleatorio, por ejemplo 32 bytes en base64url, generado con PowerShell: `[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).TrimEnd('=').Replace('+','-').Replace('/','_')`.
- Se entrega una sola vez y en la base se guarda solo el hash:
  ```sql
  INSERT INTO mail.ApiClient (SourceApp, Description, KeyHash, CanSend, CanAdmin)
  VALUES (N'tareas-programadas', N'Jobs de Hangfire', HASHBYTES('SHA2_256', '<key>'), 1, 0);
  ```
- Key de prueba para desarrollo (`Test_DataInsight`):
  ```sql
  INSERT INTO mail.ApiClient (SourceApp, Description, KeyHash, CanSend, CanAdmin)
  VALUES (N'dev-local', N'Pruebas locales con Scalar', HASHBYTES('SHA2_256', '<key>'), 1, 1);
  ```
  La misma key se guarda en user-secrets como `Scalar:ApiKey`. No se crea en Producción.
- El literal va **sin `N`** (`varchar`): así `HASHBYTES` hashea los mismos bytes que el UTF-8 de C#. Con `N'…'` hashearía UTF-16 y la key no coincidiría.

## ⚠️ Impacto
- **Seguridad (alto):**
  - la key nunca se registra (ni en logs de request, ni en excepciones, ni en problem+json);
  - `UseSerilogRequestLogging` no debe incluir headers;
  - la respuesta 401 es la misma para key ausente, inexistente, inactiva o vencida (no revela cuál).
- **Key de Scalar:** solo se lee en Development y viene de user-secrets. Un test confirma que en Production `/scalar` no existe.
- **Política de respaldo:** a partir de ES-2 todo endpoint nuevo exige key, salvo que lleve `.AllowAnonymous()`. `/health/live` debe seguir anónimo; el smoke test lo comprueba.
- **Entorno de los tests:**
  - `WebApplicationFactory` arranca en `Development`, donde ASP.NET agrega la página de excepciones de desarrollo y devuelve detalles internos;
  - el test de error no controlado y el de "sin Scalar" usan `builder.UseEnvironment("Production")`;
  - en Development solo se prueba que `/scalar` existe.
- **Sin BD en tests:**
  - `TestApiFactory` reemplaza `IApiClientStore` con `ConfigureTestServices`;
  - deja `ConnectionStrings:Mail` vacío: `MailDbContext` se registra pero nadie lo resuelve;
  - `Seq:ServerUrl` y `Logging:File:Path` en vacío vía `UseSetting`, para que los tests no escriban archivos.
- **Error no controlado en test:** `FakeApiClientStore` con `ThrowOnLookup = true` hace fallar la autenticación → 500 problem+json. Es el caso real de "BD caída al validar la key". El 503 de BD caída llega en la Fase 6 (ES-6); aquí basta con 500 `INTERNAL_ERROR`.
- **Caché de keys:** 60 s. Desactivar una key comprometida tarda hasta 1 minuto. No se cachean las keys no encontradas, para que una key recién dada de alta funcione de inmediato. El rate limit contra fuerza bruta es de la Fase 3 (ES-3).
- **Analizadores:** `TreatWarningsAsErrors`. Hay que sellar las clases, usar `ConfigureAwait` según las reglas y `LoggerMessage` si el analizador lo pide (CA1848). No suprimir reglas en bloque; si hace falta una supresión puntual, justificarla en un comentario.
- **Versión de Serilog.AspNetCore:** usar 10.0.0, que coincide con .NET 10; en caché también hay 9.0.0 y 11.0.0. Si 10.0.0 no restaura, informar y no cambiar a otra versión sin decirlo.

## Restricciones
- No tocar `Domain/`, `Data/MailDbContext.cs`, `Data/Configurations/` ni `Data/Migrations/` (modelo de ES-1).
- `Controllers/` solo contiene endpoints; la lógica de auth va en `Security/`.
- Versiones solo en `Directory.Packages.props`.
- No modificar archivos fuera de la tabla.

## Aceptación
- [ ] `dotnet build Mail.Services.slnx -c Release` sin advertencias; `dotnet test` en verde.
- [ ] `CorrelationIdTests`:
  - sin header → la respuesta trae `X-Correlation-Id` generado (32 hex);
  - con header válido → se devuelve el mismo;
  - con un header inválido (por ejemplo con espacios o de 100 caracteres) → se genera uno nuevo.
- [ ] `ApiKeyAuthTests`:
  - `GET /v1/whoami` sin key → 401 `application/problem+json` con `code` = `AUTH_INVALID_KEY` y `correlationId`;
  - con una key inexistente → 401;
  - con una key válida → 200 con su `sourceApp`;
  - con **dos keys distintas** del mismo `SourceApp` → ambas 200;
  - con una key de `CanSend = false` → 403 `AUTH_FORBIDDEN`;
  - `/health/live` sin key → 200.
- [ ] `ProblemDetailsTests` (Production):
  - el store lanza una excepción → 500 problem+json con `code` = `INTERNAL_ERROR` y `correlationId`, sin texto de la excepción en el cuerpo;
  - una ruta inexistente → 404 problem+json `NOT_FOUND`;
  - `/scalar` → 404.
- [ ] En Development: `/scalar` → 200 y `/openapi/v1.json` → 200 con el esquema `ApiKey`.
- [ ] Manual: abrir `/scalar` con `Scalar:ApiKey` en user-secrets → la key de prueba viene precargada y `GET /v1/whoami` responde 200 con `dev-local` sin escribir nada.
- [ ] Manual con `dotnet run`:
  - el log de consola trae `CorrelationId`, `Service`, `ServiceVersion`, `Environment` y `MachineName`;
  - se crea el archivo `logs/csd-mail-AAAAMMDD.log`.
- [ ] Manual: con la key `dev-local` creada con el SQL de "Alta de una API key" en `Test_DataInsight`, `GET /v1/whoami` → 200.

## Links
- [[SPRINT-01]]
- [[ES-1]] ← depende de (ApiClient, MailDbContext)
- [[ES-3]] ← usa la política `send` y el rate limit
- [[ES-11]] ← usa la política `admin`
