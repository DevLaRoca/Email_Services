# Architecture context — Mail.Services

> Esqueleto inicial (Fase 0). Actualizar con /flow:end-session cuando cambie la estructura.

## Stack
- .NET 10 (SDK fijado en `global.json`, rollForward latestFeature), `Mail.Services.slnx`.
- Versiones de paquetes centralizadas en `Directory.Packages.props` (no poner `Version` en los .csproj).
- `Directory.Build.props`: net10.0, Nullable, TreatWarningsAsErrors, analizadores latest-recommended.
- Tests: xUnit v3 sobre Microsoft.Testing.Platform (`global.json` → `test.runner`).

## Proyectos
| Proyecto | Rol |
|---|---|
| `Mail.Api` | API ASP.NET Core (controllers + minimal endpoints de salud) |
| `Mail.Test` | Tests de integración en memoria con `WebApplicationFactory<Program>` |

## Convenciones
- Endpoints de salud: `/health/live` (proceso vivo); `/health/ready` (base de datos, SMTP y cola) y `/metrics` (Prometheus), ambos anónimos pero restringidos por IP con `Monitoring:AllowedNetworks` (404 al resto; vacía = sin restricción en Development, solo loopback en otro ambiente).
- `Program` es `partial` para que lo use `WebApplicationFactory`.
- Todo servicio cumple `docs/estandar-servicio.md`; las desviaciones van en "Deuda conocida".
- Los consumidores llaman a `/v1/emails` directo con su `HttpClient`; no hay paquete cliente (ADR 0005, decisión 5; guía en `docs/servicio-correo.md` §3.1).

## Decisiones (ADR)
- 0001 Correo y reportes como servicios HTTP · 0002 Correo asíncrono con outbox ·
  0003 Crystal aislado en net48 · 0004 Scheduler Hangfire — todas en `docs/adr/`, estado Propuesto.
- 0005 Decisiones de implementación del correo · 0006 Adjuntos por referencia a File Service (base64 reemplazado por 0007) ·
  0007 Adjuntos base64 se suben a File Service y mail-services no guarda archivos — en `docs/adr/`.

## Dónde va cada cosa
En `Mail.Api/`:
- `Domain/` entidades y `RetryPolicy` (esperas entre reintentos: la usan `Sending/` para reprogramar y `Emails/` para la ventana de vencimiento de adjuntos).
- `Data/` EF (`MailDbContext`, configuraciones, migraciones) y stores (`ApiClientStore`).
- `Http/` middleware (correlación, SourceApp), `ReverseProxySetup` (`ForwardedHeaders` con `ReverseProxy:KnownProxies`/`KnownNetworks`) errores (problem+json, `ErrorCodes`) y `DocsSiteSetup` (sirve el sitio estático de `docs-site` en `/docs`).
- `Security/` autenticación por API key y políticas `send` / `admin`.
- `Logging/` configuración de Serilog.
- `Controllers/` endpoints `/v1` (solo traducen HTTP a servicio; `EmailsController` → `/v1/emails`).
- `Emails/` casos de uso de correo (`IEmailService`/`EmailService`), `RecipientMerger`, `TemplateRenderer`, `EmailCodes` y contratos de `/v1/emails` en `Emails/Contracts/`. No usa tipos MVC. De `Observability/` solo usa `MailMetrics`.
- Errores esperados (validación, 403, 409): el servicio lanza `Http/MailApiException` (status + `code`) y `Http/MailApiExceptionHandler` la convierte en problem+json. Es la convención del proyecto en lugar de un tipo resultado; no se registra como error.
- `Storage/` cliente de File Service (`IFileServiceClient`, `FileServiceClient`, `FileServiceOptions`): acceso, descarga y subida. mail-services no guarda archivos propios.
- `Configuration/` secretos cifrados con DPAPI (`DpapiSecrets`: valores `dpapi:` se descifran al arrancar). Solo usa `Microsoft.Extensions.Configuration`.
- `Observability/` métricas (`MailMetrics`), checks de `/health/ready` y refresco de la foto de la cola. Usa `Data/`, `Domain/`, `Storage/` (solo `IFileServiceClient.ProbeAsync`, para el check `fileservice`) y `Sending/` (solo `ISmtpProbe`, `SmtpOptions`, `SmtpErrorClassifier` y `SendCodes`); no usa `Emails/`, `Controllers/` ni `Http/`. `/health/ready` es anónimo: los errores salen con texto fijo y el detalle va al log.
- Dependencia permitida hacia `Observability/`: `Emails/` y `Sending/` solo usan `MailMetrics` para registrar contadores; nada más de esa carpeta. El ciclo `Sending/` ↔ `Observability/` (métricas en un sentido, `ISmtpProbe` en el otro) es aceptado: son carpetas del mismo proyecto.
- `Retention/` job diario de limpieza (`RetentionJob`, `RetentionWorker`): cuerpos y adjuntos a 30 días, y registros a 1 año; los adjuntos solo se marcan con `PurgedAt` (el archivo lo retiene File Service). Usa `Data/` y `Domain/`; `RetentionLock` es el candado SQL (`sp_getapplock`) que deja correr la retención en una sola instancia a la vez.
- `Sending/` worker y envío SMTP (`EmailWorker`, `EmailDispatcher`, `MailKitSmtpSender`, reintentos, modo prueba). Usa `Data/`, `Domain/`, `Storage/` y `MailMetrics` de `Observability/`; no usa `Emails/`, `Controllers/` ni `Http/`. El worker solo arranca con `Smtp:Host` configurado. `FileServiceBatchCache` descarga los adjuntos de File Service de un lote a `%TEMP%\mail-services-fs` (acceso solo para la cuenta del servicio; si la carpeta es de otro usuario usa una de nombre único; huérfanos de más de 1 h se borran al arrancar el worker).

Tests con BD: LocalDB vía `LocalDbFixture` (colección `db`, base `MailTest_{guid}`; sin LocalDB se omiten con `Assert.SkipUnless`) y `DbApiFactory` (con `RunWorker = true` arranca el `EmailWorker` real para probar el flujo completo). SMTP falso en proceso: `MiniSmtpServer` (captura los mensajes recibidos).

Fuera de `Mail.Api/`: `docs-site/` (Astro + Starlight; el contenido sale de `docs/` con `scripts/sync-docs.mjs`), `deploy/` (scripts PowerShell de publicación, vuelta atrás, instalación del servicio y cifrado de secretos; plantilla de configuración de Producción; ejemplo de scrape de Prometheus y dashboard de Grafana en `deploy/grafana/`), `azure-pipelines.yml` (Build + Pruebas) y `docs/despliegue.md` (procedimiento). `MonitoringAccess` (en `Observability/`) no usa `Emails/`, `Controllers/` ni `Http/`.
