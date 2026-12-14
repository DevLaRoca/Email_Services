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
- Endpoints de salud: `/health/live` (proceso vivo); `/health/ready` llega en la Fase 6.
- `Program` es `partial` para que lo use `WebApplicationFactory`.
- Todo servicio cumple `docs/estandar-servicio.md`; las desviaciones van en "Deuda conocida".

## Decisiones (ADR)
- 0001 Correo y reportes como servicios HTTP · 0002 Correo asíncrono con outbox ·
  0003 Crystal aislado en net48 · 0004 Scheduler Hangfire — todas en `docs/adr/`, estado Propuesto.

## Dónde va cada cosa
En `Mail.Api/`:
- `Domain/` entidades.
- `Data/` EF (`MailDbContext`, configuraciones, migraciones) y stores (`ApiClientStore`).
- `Http/` middleware (correlación, SourceApp) y errores (problem+json, `ErrorCodes`).
- `Security/` autenticación por API key y políticas `send` / `admin`.
- `Logging/` configuración de Serilog.
- `Controllers/` endpoints `/v1` (solo traducen HTTP a servicio; `EmailsController` → `/v1/emails`).
- `Emails/` casos de uso de correo (`IEmailService`/`EmailService`), `RecipientMerger`, `TemplateRenderer`, `EmailCodes` y contratos de `/v1/emails` en `Emails/Contracts/`. No usa tipos MVC.
- Errores esperados (validación, 403, 409): el servicio lanza `Http/MailApiException` (status + `code`) y `Http/MailApiExceptionHandler` la convierte en problem+json. Es la convención del proyecto en lugar de un tipo resultado; no se registra como error.
- `Storage/` almacenamiento de adjuntos subidos (`IAttachmentStore`, `DiskAttachmentStore`) y origen de reportes (`IReportFileSource`; stub `FolderReportFileSource` hasta `csd-reports`).
- `Sending/` worker y envío SMTP (`EmailWorker`, `EmailDispatcher`, `MailKitSmtpSender`, reintentos, modo prueba). Usa `Data/`, `Domain/` y `Storage/`; no usa `Emails/`, `Controllers/` ni `Http/`. El worker solo arranca con `Smtp:Host` configurado.

Tests con BD: LocalDB vía `LocalDbFixture` (colección `db`, base `MailTest_{guid}`; sin LocalDB se omiten con `Assert.SkipUnless`) y `DbApiFactory`.
