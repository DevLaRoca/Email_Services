# Spec — ES-6: Salud, métricas y limpieza

**Tipo:** código · **Impacto:** alto · **Ejecutor:** implement
**Depende de:** ES-4 — worker y envío SMTP (ya en `develop`)

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
- `GET /health/ready` revisa base de datos, SMTP (cacheado 30 s) y cola, y responde con el JSON del estándar (§3 de `docs/estandar-servicio.md`): 200 si todo sano, 503 si algo falla.
- `GET /metrics` expone en formato Prometheus las métricas `mail_*` de `docs/servicio-correo.md` §8 y las HTTP de ASP.NET Core.
- Un job diario borra el cuerpo y los adjuntos de los correos enviados o cancelados con más de 30 días (los `Failed` los conservan, para poder revisarlos y reintentarlos), borra los registros con más de 1 año (incluidos los `Failed`) y limpia los archivos huérfanos de la carpeta de adjuntos.
- Reintentar un correo `Failed` sin contenido responde 409 `EMAIL_PURGED`. Es una defensa: con la regla anterior un `Failed` no pierde su cuerpo, pero un dato viejo o un cambio de regla futuro no debe reencolar un correo vacío.
- El borrado del cuerpo de los correos `sensitive` al quedar `Sent` ya lo hace ES-4 (`EmailDispatcher`, test `Sensitive_BorraElCuerpoAlEnviarse`). No hay que tocarlo.

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `Directory.Packages.props` | modificar | Grupo `<!-- Salud y métricas (Fase 6) -->` con `OpenTelemetry.Extensions.Hosting` `1.21.0`, `OpenTelemetry.Instrumentation.AspNetCore` `1.21.0`, `OpenTelemetry.Exporter.Prometheus.AspNetCore` `1.21.0-beta.1` (versión fija, ADR 0005). |
| `Mail.Api/Mail.Api.csproj` | modificar | `PackageReference` sin `Version` de los tres paquetes. |
| `Mail.Api/Observability/MailMetrics.cs` | crear | Singleton con el `Meter` `"csd-mail"` y los instrumentos (ver Contratos). Guarda también la última foto de la cola que leen los gauges. |
| `Mail.Api/Observability/QueueStatsRefresher.cs` | crear | `BackgroundService`: cada `Health:QueueStatsSeconds` (15) consulta la cola y actualiza `MailMetrics.SetQueue(...)`. Un error de BD se loguea con `LoggerMessage` (Warning) y se reintenta en la siguiente vuelta, sin tumbar el host. |
| `Mail.Api/Observability/QueueStats.cs` | crear | Consulta compartida por el refresher y el health check `queue` (ver Contratos). |
| `Mail.Api/Observability/HealthOptions.cs` | crear | `HealthOptions { SmtpCacheSeconds = 30; SmtpTimeoutSeconds = 10; QueueMaxAgeSeconds = 900; QueueStatsSeconds = 15 }`, sección `Health`. |
| `Mail.Api/Observability/DatabaseHealthCheck.cs` | crear | `IHealthCheck`: `db.Database.CanConnectAsync`. Data `ms` = tiempo medido. Excepción o `false` → Unhealthy con `error`. |
| `Mail.Api/Observability/SmtpHealthCheck.cs` | crear | `IHealthCheck` singleton que usa `ISmtpProbe`. Guarda el último resultado y lo reutiliza durante `SmtpCacheSeconds` (usa `TimeProvider`). La prueba tiene un tiempo límite de `SmtpTimeoutSeconds`. `Smtp:Host` vacío → Unhealthy con `error` "SMTP no configurado", sin conectar. |
| `Mail.Api/Observability/QueueHealthCheck.cs` | crear | `IHealthCheck`: `QueueStats.ReadAsync`. Data `oldestPendingSeconds`. Si es mayor que `QueueMaxAgeSeconds` → Unhealthy. |
| `Mail.Api/Observability/HealthResponseWriter.cs` | crear | Escribe el JSON del estándar §3 (ver Contratos). |
| `Mail.Api/Observability/ObservabilitySetup.cs` | crear | `AddMailObservability(IServiceCollection, IConfiguration)`: opciones, `MailMetrics`, `QueueStats`, `QueueStatsRefresher`, health checks con nombres `database`, `smtp`, `queue`, y OpenTelemetry (`AddMeter("csd-mail")`, `AddAspNetCoreInstrumentation()`, `AddPrometheusExporter()`). `MapMailObservability(WebApplication)`: `/health/ready` y `/metrics`, ambos `AllowAnonymous()` con el límite global por IP (revisión de seguridad: no `DisableRateLimiting`). |
| `Mail.Api/Sending/ISmtpProbe.cs` | crear | `Task ProbeAsync(CancellationToken ct)`: conecta, autentica (si hay `User`), `NoOpAsync` y desconecta. Lanza la excepción de MailKit tal cual. |
| `Mail.Api/Sending/MailKitSmtpProbe.cs` | crear | Implementación con un `SmtpClient` nuevo en cada llamada, independiente de la conexión del worker. Usa `SmtpOptions` y el mismo mapeo de `Smtp:Security` que `MailKitSmtpSender`. |
| `Mail.Api/Sending/MailKitSmtpSender.cs` | modificar | `ParseSecurity` pasa de `private static` a `internal static`, para reutilizarlo en el probe. Sin otro cambio. |
| `Mail.Api/Sending/EmailDispatcher.cs` | modificar | Inyecta `MailMetrics`. Al terminar `Sent`/`PartiallySent` → `Sent(sourceApp)`. Al terminar `Failed` → `Failed(sourceApp, code)`. Cada intento SMTP → `SendDuration(elapsedMs)`. Los reintentos transitorios (`Queued`) no cuentan como fallidos. Las métricas se registran **después** de que `SaveChangesAsync` confirmó. |
| `Mail.Api/Sending/SendingSetup.cs` | modificar | Registrar `ISmtpProbe` → `MailKitSmtpProbe` (singleton). |
| `Mail.Api/Emails/EmailService.cs` | modificar | (1) `EnqueueAsync`: `metrics.Enqueued(sourceApp)` solo al crear un correo nuevo, no cuando la idempotencia devuelve uno existente. (2) `RetryAsync`: agregar `&& e.Body != null` al filtro. Si `rows == 0` y el correo existe `Failed` con `Body == null` → `MailApiException(409, ErrorCodes.EmailPurged, "El contenido del correo ya se borró por retención")`. |
| `Mail.Api/Http/ErrorCodes.cs` | modificar | `EmailPurged = "EMAIL_PURGED"` (409). |
| `Mail.Api/Storage/IAttachmentStore.cs` | modificar | `string RootPath { get; }`: raíz absoluta, para que la limpieza de huérfanos no resuelva la ruta por su cuenta (revisión de arquitectura). |
| `Mail.Api/Storage/DiskAttachmentStore.cs` | modificar | La propiedad privada `Root` pasa a ser `public string RootPath`. |
| `Mail.Api/Retention/RetentionOptions.cs` | crear | `RetentionOptions { Enabled = true; BodyDays = 30; RecordDays = 365; RunAtHour = 2; BatchSize = 500; OrphanMinAgeHours = 24 }`, sección `Retention`. |
| `Mail.Api/Retention/RetentionJob.cs` | crear | Lógica de limpieza, scoped, testeable sin host (ver Reglas de retención). Devuelve `RetentionResult(int BodiesPurged, int AttachmentsPurged, int RecordsDeleted, int OrphanFilesDeleted)`. |
| `Mail.Api/Retention/RetentionWorker.cs` | crear | `BackgroundService`: espera hasta la próxima `RunAtHour` (hora local del servidor, vía `TimeProvider`), crea un scope y ejecuta `RetentionJob.RunAsync`. Loguea el resultado (Information). Un error se loguea (Error) y espera al día siguiente, sin tumbar el host. Con `Enabled = false` no hace nada. |
| `Mail.Api/Retention/RetentionSetup.cs` | crear | `AddMailRetention(IServiceCollection, IConfiguration)`. |
| `Mail.Api/Program.cs` | modificar | `AddMailObservability` y `AddMailRetention`; `app.MapMailObservability()` junto a `/health/live`; quitar el comentario "llega en la Fase 6". |
| `Mail.Api/appsettings.json` | modificar | Secciones `Health` y `Retention` con los valores por defecto. |
| `Mail.Test/TestApiFactory.cs` | modificar | Quitar también `QueueStatsRefresher` y `RetentionWorker` (igual que `EmailWorker`); `UseSetting("Retention:Enabled", "false")`. Reemplazar `ISmtpProbe` por `FakeSmtpProbe` sano. |
| `Mail.Test/Db/DbApiFactory.cs` | modificar | Lo mismo que `TestApiFactory`. |
| `Mail.Test/Observability/FakeSmtpProbe.cs` | crear | `ISmtpProbe` con `Exception? Fail` y un contador `Calls`. |
| `Mail.Test/Observability/HealthReadyTests.cs` | crear | Tests de `/health/ready` (ver Aceptación). |
| `Mail.Test/Observability/SmtpHealthCheckTests.cs` | crear | Caché y "no configurado", con `FakeSmtpProbe` y un `TimeProvider` falso (copiar el patrón `FakeTime` de `EmailDispatcherTests`). |
| `Mail.Test/Observability/MetricsTests.cs` | crear | `GET /metrics` con `DbApiFactory`. |
| `Mail.Test/Retention/RetentionJobTests.cs` | crear | Colección `db` (LocalDB) y carpeta temporal de adjuntos. |
| `Mail.Test/Emails/EmailsQueryTests.cs` | modificar | Test de retry sobre un correo purgado → 409 `EMAIL_PURGED`. |
| `Mail.Test/Sending/EmailDispatcherTests.cs` | modificar | Construir `EmailDispatcher` con `MailMetrics`. Agregar un test: `Sent` incrementa `mail_sent` y un fallo transitorio no incrementa `mail_failed` (con `MeterListener`). |
| `docs/servicio-correo.md` | modificar | §3 `/health/ready` y `/metrics`. §7 claves `Health:*` y `Retention:*`. §8 nombres finales de las métricas y la regla de `oldestPendingSeconds`. §3 o §6: `EMAIL_PURGED`. §11: quitar la fila "Adjuntos huérfanos…", que ya resuelve el job. §12: historial. |
| `docs/context/architecture-context.md` | modificar | Carpetas `Observability/` y `Retention/`; `/health/ready` ya existe. |

## Contratos

```csharp
// Mail.Api/Observability/MailMetrics.cs
public sealed class MailMetrics : IDisposable
{
    public const string MeterName = "csd-mail";
    public MailMetrics(IMeterFactory meterFactory);
    public void Enqueued(string sourceApp);                  // counter  "mail_enqueued"   tag sourceApp
    public void Sent(string sourceApp);                      // counter  "mail_sent"       tag sourceApp
    public void Failed(string sourceApp, string errorCode);  // counter  "mail_failed"     tags sourceApp, errorCode
    public void SendDuration(int elapsedMs);                 // histogram "mail_send_duration_ms" (sin unit)
    public void SetQueue(QueueSnapshot snapshot);            // lo leen los gauges
}
// Gauges observables: "mail_queue_pending" (tag priority = "High"|"Normal"|"Low", uno por valor de EmailPriority)
//                     "mail_queue_oldest_seconds"
// Instrumentos SIN unit: el exporter agregaría un sufijo de unidad al nombre. Los counters salen como mail_*_total.

// Mail.Api/Observability/QueueStats.cs
public sealed record QueueSnapshot(IReadOnlyDictionary<EmailPriority, int> PendingByPriority, int OldestPendingSeconds);
public sealed class QueueStats(MailDbContext db, TimeProvider time)
{
    // Pendientes = Status Queued (cualquier NextAttemptAt), agrupados por Priority.
    // OldestPendingSeconds = max(0, now - min(NextAttemptAt)) solo entre los Queued con NextAttemptAt <= now
    //   (un reintento programado a 6 h no cuenta como atascado); 0 si no hay ninguno.
    public Task<QueueSnapshot> ReadAsync(CancellationToken ct);
}

// Mail.Api/Sending/ISmtpProbe.cs
public interface ISmtpProbe { Task ProbeAsync(CancellationToken ct); }

// Mail.Api/Retention/RetentionJob.cs
public sealed record RetentionResult(int BodiesPurged, int AttachmentsPurged, int RecordsDeleted, int OrphanFilesDeleted);
public sealed class RetentionJob(MailDbContext db, IAttachmentStore store, IOptions<RetentionOptions> options,
    TimeProvider time, ILogger<RetentionJob> logger)
// La raíz de adjuntos sale de IAttachmentStore.RootPath (nuevo, revisión de arquitectura): una sola resolución de ruta.
{
    public Task<RetentionResult> RunAsync(CancellationToken ct);
}
```

JSON de `/health/ready` (`application/json`, camelCase). `ms` en todos los checks; `error` solo si falla, con texto fijo (revisión de seguridad #1 y #2: el endpoint es anónimo). En `smtp` va `{código}: {mensaje público}` de `SmtpErrorClassifier`/`SendCodes`, y en `database`/`queue` un mensaje genérico. El detalle de la excepción solo va al log (Warning); `oldestPendingSeconds` solo en `queue`. `version` = `AssemblyInformationalVersion` sin el sufijo `+commit`:

```json
{
  "status": "Unhealthy",
  "checks": {
    "database": { "status": "Healthy", "ms": 12 },
    "smtp":     { "status": "Unhealthy", "ms": 10003, "error": "Connection refused 192.168.x.x:25" },
    "queue":    { "status": "Healthy", "ms": 8, "oldestPendingSeconds": 40 }
  },
  "version": "0.1.0"
}
```
Código HTTP: Healthy → 200; Unhealthy → 503 (por defecto de `HealthCheckOptions.ResultStatusCodes`).

### Reglas de retención (`RetentionJob.RunAsync`, en este orden)
"Terminado" = `Sent`, `PartiallySent`, `Failed` o `Cancelled`. "Purgable" = terminado **excepto `Failed`** (decisión del usuario: los fallidos conservan cuerpo y adjuntos hasta el borrado de 1 año). Nunca se tocan `Queued` ni `Sending`. `now` sale de `TimeProvider`, en UTC. Todo el trabajo va en lotes de `BatchSize` hasta que un lote vuelva vacío.
1. **Adjuntos** de correos purgables con `CreatedAt < now - BodyDays` y `PurgedAt == null`. Si `StorageKind == Disk` → `store.DeleteAsync(StorageRef)`; luego `PurgedAt = now`. Para `Report` solo se marca `PurgedAt`, porque no hay archivo propio. Si falla el borrado de un archivo, se loguea Warning y no se marca, para que se reintente al día siguiente.
2. **Cuerpos:** `ExecuteUpdate` `Body = null` en correos purgables con `CreatedAt < now - BodyDays` y `Body != null`.
3. **Registros:** `ExecuteDelete` de correos terminados con `CreatedAt < now - RecordDays`. Recipients, attempts y attachments se borran en cascada por la BD. Antes se borran del disco los adjuntos `Disk` de esos correos que aún no tengan `PurgedAt`.
4. **Huérfanos:** se recorren los archivos bajo la raíz de `Attachments:Path` con `LastWriteTimeUtc < now - OrphanMinAgeHours`. La ruta relativa usa `/`, como el `StorageRef` que genera `DiskAttachmentStore`. Se consulta en bloques de 500 cuáles existen en `EmailAttachment.StorageRef` con `StorageKind == Disk` y `PurgedAt == null`; los que no existen se borran con `store.DeleteAsync`. Las carpetas vacías que quedan se eliminan, pero nunca la raíz. Si la raíz no existe, se omite el paso.

## ⚠️ Impacto
- **Borra datos.** El job elimina cuerpos, archivos y filas en la base DataInsight (esquema `mail`). Las reglas y los días van exactamente como están arriba. Los tests usan LocalDB, nunca `Test_DataInsight`.
- **Endpoints anónimos nuevos:** `/health/ready` y `/metrics`. Prometheus y Uptime Kuma no mandan API key. `/metrics` expone los nombres de `SourceApp` y los códigos de error; `/health/ready` muestra solo errores con texto fijo, y el detalle va al log. Es aceptable dentro de la red interna (el estándar lo pide así). Al publicar fuera de la red hay que restringirlos, lo que queda para ES-9.
- **Paquete prerelease:** `OpenTelemetry.Exporter.Prometheus.AspNetCore` `1.21.0-beta.1` ya está anotado como deuda en `servicio-correo.md` §11.
- **Comportamiento existente que cambia:** `POST /v1/emails/{id}/retry` sobre un correo purgado pasa de reencolarlo con el cuerpo vacío a responder 409 `EMAIL_PURGED`.
- **Varias instancias:** el job puede correr a la vez en dos instancias. Todo es idempotente: un `DeleteAsync` de un archivo que ya no existe no falla, y los updates y deletes repiten sin efecto. No se agrega lock.
- **Tests:** los hosts de prueba no deben correr el refresher ni el retention worker, igual que ya pasa con `EmailWorker`. El health `smtp` en tests usa `FakeSmtpProbe`, nunca el SMTP real de los user-secrets del desarrollador.
- **Grafana:** el dashboard se arma al desplegar (ES-9); este issue solo expone `/metrics`.
- **Alertas a IT:** este issue deja `/health/ready` en 503 cuando algo falla (SMTP sin configurar o caído, BD caída, cola atascada > 15 min). El aviso al departamento de IT (Uptime Kuma consultando `/health/ready` cada 60 s → Teams o SMTP directo, nunca `csd-mail`) se configura en ES-9.

## Restricciones
- No cruzar capas:
  - `Observability/` y `Retention/` usan `Data/`, `Domain/`, `Storage/` y `Sending/` (solo `ISmtpProbe` y `SmtpOptions`).
  - No usan `Emails/`, `Controllers/` ni `Http/`.
  - `Emails/` y `Sending/` usan `MailMetrics`, sin nada más de `Observability/`.
- Logs con `LoggerMessage` (CA1848); `ConfigureAwait(false)` en `Mail.Api`; cero advertencias (`TreatWarningsAsErrors`).
- Versiones solo en `Directory.Packages.props`.
- No modificar archivos fuera de la tabla. Sin migraciones: `EmailAttachment.PurgedAt` ya existe.

## Aceptación
- [ ] `dotnet build Mail.Services.slnx -c Release` sin advertencias. `dotnet test` en verde con 0 omitidos (LocalDB disponible). `dotnet ef migrations has-pending-model-changes --project Mail.Api` sin cambios.
- [ ] `HealthReadyTests`:
  - todo sano → 200 con `status`, `checks.database|smtp|queue` y `version`;
  - `FakeSmtpProbe.Fail` → 503 con `checks.smtp.status = "Unhealthy"` y `error`;
  - un correo `Queued` con `NextAttemptAt` vencido hace 1000 s → 503 y `checks.queue.oldestPendingSeconds >= 1000`;
  - un correo `Queued` con `NextAttemptAt` en el futuro → `queue` Healthy;
  - `/health/ready` responde sin API key.
- [ ] `SmtpHealthCheckTests`:
  - dos llamadas en menos de 30 s → `Calls == 1`;
  - después de 31 s → `Calls == 2`;
  - `Smtp:Host` vacío → Unhealthy "SMTP no configurado" y `Calls == 0`.
- [ ] `MetricsTests`: después de encolar un correo, `GET /metrics` (sin API key) devuelve 200 y contiene `mail_enqueued_total` con `sourceApp`, y `mail_queue_pending`.
- [ ] `EmailDispatcherTests`: `Sent` incrementa `mail_sent`; un fallo transitorio no incrementa `mail_failed`; un permanente sí, con `errorCode`.
- [ ] `RetentionJobTests`:
  - un correo `Sent` de 31 días queda sin cuerpo, su archivo `Disk` se borra y queda `PurgedAt`;
  - un `Failed` de 31 días conserva cuerpo y archivo;
  - un `Failed` de 366 días se borra;
  - uno de 29 días no cambia;
  - uno `Queued` de 40 días no cambia;
  - uno de 366 días se borra con sus recipients, attempts y attachments;
  - un archivo sin fila de 2 días se borra; uno sin fila de 1 hora se conserva; uno referenciado se conserva;
  - una segunda ejecución devuelve todo en 0.
- [ ] Retry de un `Failed` con `Body = null` → 409 `EMAIL_PURGED`. Un `Failed` con cuerpo sigue reencolándose.
- [ ] Manual: `/health/ready` con la API local y el SMTP real → 200 con los 3 checks; con `Smtp:Host` inválido → 503 y `smtp` con el error.
- [ ] Manual: `/metrics` en el navegador muestra `mail_sent_total` después de enviar un correo.

## Links
- [[SPRINT-01]]
- [[ES-4]] ← depende de
- [[ES-9]] ← dashboard Grafana y restricción de endpoints al publicar
