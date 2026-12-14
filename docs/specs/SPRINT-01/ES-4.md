# Spec — ES-4: Fase 4 — Worker y envío SMTP (cola, reintentos, modo prueba)

**Tipo:** código · **Impacto:** alto · **Ejecutor:** implement
**Depende de:** ES-3 — correos `Queued`, `IAttachmentStore`, `LocalDbFixture`

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
Los correos `Queued` se envían por SMTP con un worker dentro del mismo servicio.
- Toma lotes con bloqueo de fila (`UPDLOCK, READPAST`), `high` primero; varias instancias no duplican.
- Al arrancar, devuelve a la cola los `Sending` huérfanos.
- Errores transitorios: reintento con backoff (1 min, 5 min, 30 min, 2 h, 6 h). Errores permanentes: `Failed` sin reintento.
- Cada intento queda en `EmailAttempt` y cada destinatario con su resultado. Estado final `Sent`, `PartiallySent` o `Failed`.
- Límite de envíos por minuto.
- Modo prueba: redirige, vacía CC/BCC, `[PRUEBA]` en el asunto.
- Remitente del `ApiClient`.
- El cuerpo `sensitive` se borra al enviarse.

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `Directory.Packages.props` | modificar | Grupo `<!-- Envío SMTP (Fase 4) -->`: `MailKit` 5.0.0 (en caché local; trae `MimeKit`) |
| `Mail.Api/Mail.Api.csproj` | modificar | `PackageReference Include="MailKit"` sin versión |
| `Mail.Api/Sending/SendingOptions.cs` | crear | `SmtpOptions`, `SendingOptions`, `TestModeOptions` (ver Contratos) |
| `Mail.Api/Sending/SendCodes.cs` | crear | Códigos de error de envío y sus mensajes públicos |
| `Mail.Api/Sending/ISmtpSender.cs` | crear | Abstracción de envío + `SmtpSendResult` |
| `Mail.Api/Sending/MailKitSmtpSender.cs` | crear | Implementación MailKit: conecta, autentica, envía, registra rechazos por destinatario |
| `Mail.Api/Sending/SmtpErrorClassifier.cs` | crear | Excepción → `(code, transitorio)`. Puro |
| `Mail.Api/Sending/RetryPolicy.cs` | crear | Número de intento → demora o `null` (agotado). Puro |
| `Mail.Api/Sending/TestModeRewriter.cs` | crear | Aplica el modo prueba a destinatarios y asunto. Puro |
| `Mail.Api/Sending/MimeMessageFactory.cs` | crear | Arma el `MimeMessage` (remitente, destinatarios, asunto, HTML, adjuntos e inline) |
| `Mail.Api/Sending/EmailDispatcher.cs` | crear | Scoped. `RecoverOrphansAsync`, `ClaimBatchAsync`, `ProcessAsync`: la lógica del worker, testeable sin el host |
| `Mail.Api/Sending/SendThrottle.cs` | crear | Singleton con `TokenBucketRateLimiter` para `Sending:MaxPerMinute` |
| `Mail.Api/Sending/EmailWorker.cs` | crear | `BackgroundService`: recupera huérfanos (al arrancar y cada `OrphanMinutes`), reclama y procesa lotes, cierra la conexión SMTP al final de cada lote |
| `Mail.Api/Sending/SendingSetup.cs` | crear | `AddMailSending(this IServiceCollection, IConfiguration)` |
| `Mail.Api/Storage/IAttachmentStore.cs` | modificar | Agregar `Stream? OpenRead(string storageRef)`: el worker lee los adjuntos guardados en ES-3 |
| `Mail.Api/Storage/DiskAttachmentStore.cs` | modificar | Implementar `OpenRead` con el mismo chequeo de raíz que `DeleteAsync` (con separador final) |
| `Mail.Api/Program.cs` | modificar | `builder.Services.AddMailSending(builder.Configuration);` después de `AddMailEmails` |
| `Mail.Api/appsettings.json` | modificar | Secciones `Smtp`, `Sending`, `TestMode` (ver Contratos) |
| `Mail.Test/Sending/FakeSmtpSender.cs` | crear | `ISmtpSender` programable: resultado o excepción por llamada; guarda los mensajes enviados |
| `Mail.Test/Sending/SmtpErrorClassifierTests.cs` | crear | Unit |
| `Mail.Test/Sending/RetryPolicyTests.cs` | crear | Unit |
| `Mail.Test/Sending/TestModeRewriterTests.cs` | crear | Unit |
| `Mail.Test/Sending/MimeMessageFactoryTests.cs` | crear | Unit |
| `Mail.Test/Sending/SendThrottleTests.cs` | crear | Unit |
| `Mail.Test/Sending/EmailDispatcherTests.cs` | crear | LocalDB (colección `db`, `LocalDbFixture` de ES-3) |
| `Mail.Test/TestApiFactory.cs` | modificar | Desactiva el worker en el host de pruebas (`Sending:Enabled=false`, `Smtp:Host` vacío y quita `EmailWorker`): corre en Development y carga los user-secrets del desarrollador, así que sin esto enviaría por el SMTP real los correos de la base de pruebas |
| `Mail.Test/Db/DbApiFactory.cs` | modificar | Igual que `TestApiFactory` |
| `Mail.Test/Sending/MailKitSmtpSenderTests.cs` | crear | Reuso y descarte de la conexión contra un servidor SMTP mínimo en el test |
| `docs/servicio-correo.md` | modificar | §6: backoff exacto, códigos de error con su mensaje público, "al menos una vez", modo prueba. §7: claves `Smtp:*`, `Sending:*`, `TestMode:*`. §11: deudas (ver ⚠️) |
| `docs/context/architecture-context.md` | modificar | "Dónde va cada cosa": `Sending/` worker y envío SMTP; el worker solo arranca con `Smtp:Host` configurado |

## Contratos

**Capas**
- `Sending/` usa `Data/MailDbContext`, `Domain/` y `Storage/IAttachmentStore`.
- No usa `Emails/`, `Controllers/` ni `Http/`.

**Opciones (`Sending/SendingOptions.cs`)**
```csharp
public sealed class SmtpOptions        // sección "Smtp"
{
    public string Host { get; set; } = "";          // vacío = el worker no arranca
    public int Port { get; set; } = 587;
    public string User { get; set; } = "";          // vacío = sin autenticación
    public string Password { get; set; } = "";      // user-secrets / variable de entorno; nunca en appsettings
    public string Security { get; set; } = "Auto";  // Auto | StartTls | SslOnConnect | None → MailKit.Security.SecureSocketOptions
    public int TimeoutMs { get; set; } = 30000;
    public string FromAddress { get; set; } = "";   // remitente por defecto si el ApiClient no tiene
    public string FromName { get; set; } = "";
}
public sealed class SendingOptions     // sección "Sending"
{
    public bool Enabled { get; set; } = true;
    public int BatchSize { get; set; } = 20;
    public int MaxPerMinute { get; set; } = 120;     // ≤ 0 = sin límite
    public int PollIntervalSeconds { get; set; } = 5;
    public int OrphanMinutes { get; set; } = 10;
}
public sealed class TestModeOptions    // sección "TestMode"
{
    public string RedirectTo { get; set; } = "";     // vacío = modo prueba apagado. Varias separadas por ';'
    public int MaxRecipients { get; set; } = 3;
}
```
Agregar a `appsettings.json`:
```json
"Smtp": { "Host": "", "Port": 587, "User": "", "Password": "", "Security": "Auto", "TimeoutMs": 30000, "FromAddress": "", "FromName": "" },
"Sending": { "Enabled": true, "BatchSize": 20, "MaxPerMinute": 120, "PollIntervalSeconds": 5, "OrphanMinutes": 10 },
"TestMode": { "RedirectTo": "", "MaxRecipients": 3 }
```

**`SendCodes`**
```csharp
public static class SendCodes
{
    public const string Timeout              = "SMTP_TIMEOUT";            // transitorio
    public const string Connection           = "SMTP_CONNECTION";         // transitorio
    public const string Temporary            = "SMTP_TEMPORARY";          // transitorio (4xx)
    public const string Error                = "SMTP_ERROR";              // permanente (no clasificado: falla de inmediato)
    public const string Auth                 = "SMTP_AUTH";               // permanente
    public const string Rejected             = "SMTP_REJECTED";           // permanente (5xx o todos los destinatarios rechazados)
    public const string Config               = "SMTP_CONFIG";             // permanente (TLS, remitente sin configurar)
    public const string AttachmentUnavailable = "ATTACHMENT_UNAVAILABLE"; // permanente

    /// Mensaje que se guarda en EmailMessage.LastErrorMessage y ve el cliente en GET: fijo por código,
    /// sin host, usuario ni texto del servidor. El detalle va en EmailAttempt.ErrorMessage y en el log.
    public static string PublicMessage(string code);
}
```
Mensajes públicos:
- `SMTP_TIMEOUT`: "Tiempo de espera agotado con el servidor de correo".
- `SMTP_CONNECTION`: "No se pudo conectar con el servidor de correo".
- `SMTP_TEMPORARY`: "El servidor de correo rechazó temporalmente el envío".
- `SMTP_ERROR`: "Error al enviar el correo".
- `SMTP_AUTH`: "Error de autenticación con el servidor de correo".
- `SMTP_REJECTED`: "El servidor de correo rechazó el mensaje o sus destinatarios".
- `SMTP_CONFIG`: "Configuración de envío inválida".
- `ATTACHMENT_UNAVAILABLE`: "Un adjunto no está disponible".

**`ISmtpSender`**
```csharp
public interface ISmtpSender
{
    /// Envía el mensaje. Rechazos por destinatario (RCPT 5xx/4xx) NO lanzan: van en el resultado.
    /// Cualquier otro error lanza la excepción de MailKit/IO tal cual; la clasifica SmtpErrorClassifier.
    Task<SmtpSendResult> SendAsync(MimeMessage message, CancellationToken ct);
}
public sealed record SmtpSendResult(IReadOnlyList<RejectedRecipient> Rejected, string? ServerResponse);
public sealed record RejectedRecipient(string Address, int StatusCode, string Response);
```

**`MailKitSmtpSender`**
- **Una conexión por lote** (cambio aprobado en la revisión, reemplaza "una por mensaje"):
  - `SendAsync` abre la conexión si no hay una viva (`Connect` → `Authenticate` si `User` no está vacío) y la reusa en los siguientes correos; si estuvo ociosa más de 30 s, la reabre;
  - **cualquier excepción descarta la conexión** (sin `QUIT`) y se relanza: el error queda en el `EmailAttempt` del correo que lo provocó y el siguiente correo abre una conexión limpia. Log `Warning` con el tipo de error y cuántos correos llevaba esa conexión;
  - `CloseAsync(ct)` (nuevo en `ISmtpSender`) hace `Disconnect(true)` y no lanza por errores del servidor; el worker lo llama al terminar cada lote;
  - acceso serializado con `SemaphoreSlim`; implementa `IDisposable`.
- `Timeout = TimeoutMs`.
- Rechazos por destinatario (API de MailKit 5.0.0, confirmada en `MailKit.xml`):
  - `SmtpClient` normal, sin subclase;
  - subclase interna `sealed` de `MailKit.Net.Smtp.SmtpSendRequest` (constructor `(MimeMessage)`) que sobrescribe `OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response)` y guarda `(recipient.Address, (int)response.StatusCode, response.Response)` sin lanzar. La documentación dice: "Override this method to not throw in order to send the message to the remaining recipients";
  - enviar con la sobrecarga de `SmtpClient.SendAsync` que recibe `(FormatOptions.Default, request, ct)`, y tomar `ServerResponse` del `SendResult` o del string que devuelva esa sobrecarga, según su tipo de retorno;
  - `OnNoRecipientsAccepted` **no** se sobrescribe: su implementación por defecto lanza `SmtpCommandException`, y el clasificador la vuelve `SMTP_REJECTED` (permanente);
  - si una de estas firmas no compila tal cual, reportar y detenerse.
- Nunca registrar `Password`. Tampoco registrar el cuerpo ni el asunto de un correo `Sensitive`.

**`SmtpErrorClassifier`**
```csharp
public static class SmtpErrorClassifier
{
    public static (string Code, bool Transient) Classify(Exception ex);
}
```
| Excepción | Código | Transitorio |
|---|---|---|
| `MailKit.Security.AuthenticationException` | `SMTP_AUTH` | no |
| `MailKit.Security.SslHandshakeException` | `SMTP_CONFIG` | no |
| `SmtpCommandException` con `(int)StatusCode` 400–499 | `SMTP_TEMPORARY` | sí |
| `SmtpCommandException` con 500–599 | `SMTP_REJECTED` | no |
| `TimeoutException`, u `OperationCanceledException` que **no** viene del token de parada | `SMTP_TIMEOUT` | sí |
| `SmtpProtocolException`, `IOException`, `System.Net.Sockets.SocketException`, `ServiceNotConnectedException` | `SMTP_CONNECTION` | sí |
| `AttachmentUnavailableException` (propia, interna de `Sending/`) | `ATTACHMENT_UNAVAILABLE` | no |
| `SendingConfigException` (propia: remitente sin configurar) | `SMTP_CONFIG` | no |
| cualquier otra | `SMTP_ERROR` | **no** (decisión: un error desconocido falla de inmediato, no se reintenta) |

- Recorrer `InnerException` si la externa no clasifica.
- El token de parada lo maneja el dispatcher: si `ct.IsCancellationRequested`, no se clasifica, se relanza.

**`RetryPolicy`**
```csharp
public static class RetryPolicy
{
    public static readonly TimeSpan[] Delays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30), TimeSpan.FromHours(2), TimeSpan.FromHours(6)];
    /// attempts = intentos ya hechos (incluido el que acaba de fallar), 1-based. Devuelve null si se agotaron.
    public static TimeSpan? NextDelay(int attempts) => attempts >= 1 && attempts <= Delays.Length ? Delays[attempts - 1] : null;
}
```
- Fallo transitorio en el intento 1 → reintento en 1 min; en el 5 → reintento en 6 h; en el 6 → `Failed`. Máximo 6 intentos.

**`TestModeRewriter`**
```csharp
public static class TestModeRewriter
{
    /// Si options.RedirectTo está vacío → devuelve la entrada sin cambios y Active=false.
    public static TestModeResult Apply(TestModeOptions options, string environmentName, string subject,
        IReadOnlyList<(string Address, RecipientKind Kind)> recipients);
}
public sealed record TestModeResult(bool Active, string Subject,
    IReadOnlyList<(string Address, RecipientKind Kind)> SendTo, string? OriginalRecipientsNote);
```
- Activo:
  - `SendTo` = direcciones de `RedirectTo` (separadas por `;`, sin vacías ni repetidas), todas `To`, recortadas a `MaxRecipients` (≥ 1);
  - CC y BCC vacíos;
  - `Subject` = `"[PRUEBA] " + subject`, sin duplicar el prefijo si ya lo trae;
  - `OriginalRecipientsNote` = recuadro HTML que distingue el correo de uno de Producción: `<div style="border:2px solid #d9534f;background:#fff3cd;padding:8px;margin-bottom:12px;font-family:Arial,sans-serif"><strong>CORREO DE PRUEBA — ambiente {environmentName}</strong><br>Destinatarios originales — Para: …; CC: …; CCO: …</div>`. Todos los valores codificados con `HtmlEncoder.Default`. `MimeMessageFactory` lo antepone al cuerpo;
  - `environmentName` = `IHostEnvironment.EnvironmentName` (el dispatcher lo recibe por constructor).

**`MimeMessageFactory`**
```csharp
public sealed class MimeMessageFactory(IAttachmentStore store)
{
    /// Lanza AttachmentUnavailableException si un adjunto Disk no existe o es StorageKind.Report (ES-5).
    public MimeMessage Build(EmailMessage email, string fromAddress, string? fromName, TestModeResult routing);
}
```
- `From` = `fromName <fromAddress>`.
- To/Cc/Bcc desde `routing.SendTo`.
- `Subject` = `routing.Subject`.
- `BodyBuilder.HtmlBody` = `(routing.OriginalRecipientsNote ?? "") + email.Body`.
- Adjuntos:
  - `Inline` → `LinkedResources` con `ContentId`;
  - el resto → `Attachments`;
  - `ContentType` del registro.
- Los streams de `OpenRead` se cierran al hacer dispose del `MimeMessage`; el dispatcher lo hace con `using`.
- `email.Layout`/`Signature` no se aplican aquí (ES-5): el HTML va tal cual.

**`SendThrottle`**
```csharp
public sealed class SendThrottle(IOptions<SendingOptions> options) : IDisposable
{
    /// Espera un permiso (TokenBucket: TokenLimit = MaxPerMinute, TokensPerPeriod = MaxPerMinute,
    /// ReplenishmentPeriod = 1 min, QueueLimit = int.MaxValue, AutoReplenishment = true). MaxPerMinute ≤ 0 → no espera.
    public ValueTask WaitAsync(CancellationToken ct);
    /// Para tests: intenta sin esperar.
    public bool TryAcquire();
}
```

**`EmailDispatcher` (scoped; constructor: `MailDbContext`, `ISmtpSender`, `MimeMessageFactory`, `SendThrottle`, `IOptions<SmtpOptions>`, `IOptions<SendingOptions>`, `IOptions<TestModeOptions>`, `IHostEnvironment`, `TimeProvider`, `ILogger<EmailDispatcher>`)**
```csharp
public Task<int> RecoverOrphansAsync(CancellationToken ct);
public Task<IReadOnlyList<Guid>> ClaimBatchAsync(CancellationToken ct);
public Task ProcessAsync(Guid emailId, CancellationToken ct);
```
- `RecoverOrphansAsync`: `ExecuteUpdateAsync` → `Status = Queued`, `SendingStartedAt = null` donde `Status == Sending && SendingStartedAt < ahora − OrphanMinutes`. Registra cuántos (Information).
- `ClaimBatchAsync`, con `db.Database.SqlQuery<Guid>` y parámetro `@batch`:
  ```sql
  WITH next AS (
      SELECT TOP (@batch) EmailId, Status, SendingStartedAt, Attempts
      FROM mail.EmailMessage WITH (UPDLOCK, READPAST, ROWLOCK)
      WHERE Status = 'Queued' AND NextAttemptAt <= SYSUTCDATETIME()
      ORDER BY Priority, NextAttemptAt)
  UPDATE next SET Status = 'Sending', SendingStartedAt = SYSUTCDATETIME(), Attempts = Attempts + 1
  OUTPUT inserted.EmailId AS [Value];
  ```
  Sin componer LINQ sobre el `SqlQuery`: directo `ToListAsync`.
- `ProcessAsync(id)`:
  1. Cargar el mensaje con `Recipients`, `Attachments` y `ApiClient` (tracking). Si no está `Sending` → salir.
  2. Remitente: `ApiClient.FromAddress`/`FromName`; si es null, `Smtp:FromAddress`/`FromName`. Sin ninguno → `SendingConfigException`. Copiar el remitente usado a `EmailMessage.FromAddress`/`FromName`.
  3. Destinatarios `Pending` → `TestModeRewriter.Apply`. Si `Active` → `TestModeActive = true`.
  4. `await throttle.WaitAsync(ct)`; luego **renovar el reclamo** (cambio aprobado en la revisión): `SendingStartedAt = ahora` + `SaveChangesAsync` con la concurrencia de `RowVersion`. Si lanza `DbUpdateConcurrencyException` (otra instancia lo devolvió a la cola o lo tomó) → log `Warning` y salir sin enviar ni guardar. La renovación va **fuera** del `try` que clasifica errores de envío: otro error de BD sube al worker y el correo queda `Sending` para la recuperación de huérfanos, nunca `Failed`. Así `OrphanMinutes` cuenta desde cada envío y no desde el reclamo del lote. Después `MimeMessageFactory.Build` + `sender.SendAsync`, midiendo con `Stopwatch`.
  5. Éxito:
     - sin modo prueba:
       - destinatarios `Pending` que no están en `Rejected` → `Sent`;
       - los rechazados → `Rejected`, con `SmtpStatus` = código y texto recortado a 100;
     - con modo prueba: todos los originales `Pending` → `Sent`, con `SmtpStatus = "modo prueba: redirigido"`, salvo que se rechace la dirección de redirección (en ese caso se trata como rechazo de todos);
     - estado: `Sent` si no hubo rechazos y `PartiallySent` si hubo; `SentAt` = ahora; `LastErrorCode` y `LastErrorMessage` en null (en `PartiallySent`, `LastErrorCode = SMTP_REJECTED` y el mensaje público);
     - `EmailAttempt` con `Result` `Sent` o `PartiallySent`, `SmtpStatus` = `ServerResponse` recortado.
     - **`Sensitive` → `Body = null`** al quedar `Sent` o `PartiallySent`.
  6. Excepción (salvo cancelación por parada): `(code, transient) = Classify(ex)`.
     - `transient` y `RetryPolicy.NextDelay(Attempts)` no es null → `Status = Queued`, `NextAttemptAt = ahora + delay`, `SendingStartedAt = null`;
     - si no → `Status = Failed`, `SendingStartedAt = null`;
     - `LastErrorCode = code`, `LastErrorMessage = SendCodes.PublicMessage(code)`;
     - `EmailAttempt` con `Result` `TransientError` o `PermanentError`, `ErrorCode`, `ErrorMessage` = `ex.Message` recortado a 2000 (detalle interno, no se expone), `SmtpStatus` = código SMTP si es `SmtpCommandException`;
     - log `Warning` (transitorio) o `Error` (permanente) con `EmailId`, `SourceApp`, `CorrelationId` y `code`. **Nunca** cuerpo, asunto `Sensitive` ni contraseña.
  7. Un solo `SaveChangesAsync` al final.
  8. Si `ct` se cancela por parada: no se guarda nada. El correo queda `Sending` y lo recupera `RecoverOrphansAsync`.
- Logging con `LoggerMessage` (CA1848). `LogContext.PushProperty("EmailId", …)` y `("CorrelationId", email.CorrelationId)` alrededor del procesamiento.

**`EmailWorker : BackgroundService`**
- Constructor: `IServiceScopeFactory`, `ISmtpSender`, `IOptions<SendingOptions>`, `IOptions<SmtpOptions>`, `TimeProvider`, `ILogger<EmailWorker>`.
- `ExecuteAsync`:
  - si `!Enabled` o `Smtp:Host` vacío → log `Warning` "worker de envío desactivado" y return;
  - `RecoverOrphansAsync` al arrancar y luego cada `OrphanMinutes`, siempre entre lotes (cambio aprobado en la revisión, hallazgo #1);
  - bucle: scope → `ClaimBatchAsync` → por cada id, `ProcessAsync` en **su propio scope**, con `try/catch` por correo: un error fuera del envío (BD caída al guardar) se registra con el `EmailId` y el lote sigue; ese correo queda `Sending` hasta la próxima recuperación de huérfanos;
  - al terminar el lote, `sender.CloseAsync` en `finally`;
  - lote vacío → `Task.Delay(PollIntervalSeconds, timeProvider, ct)`;
  - excepción no esperada del bucle (BD caída) → log `Error` y espera `PollIntervalSeconds` antes de seguir, sin matar el host.

**`SendingSetup.AddMailSending`**
- `Configure<SmtpOptions/SendingOptions/TestModeOptions>`.
- `TryAddSingleton(TimeProvider.System)`.
- `AddSingleton<SendThrottle>()`, `AddSingleton<ISmtpSender, MailKitSmtpSender>()`.
- `AddScoped<MimeMessageFactory>()`, `AddScoped<EmailDispatcher>()`.
- `AddHostedService<EmailWorker>()`.

**`IAttachmentStore.OpenRead`**
```csharp
/// null si el archivo no existe o la ruta sale de la raíz.
Stream? OpenRead(string storageRef);
```

**Tests con BD (`EmailDispatcherTests`)**
- Usan `LocalDbFixture` (ES-3) y construyen `EmailDispatcher` a mano:
  - `MailDbContext` con la cadena de la fixture;
  - `FakeSmtpSender`;
  - `DiskAttachmentStore` sobre una carpeta temporal;
  - `FakeTimeProvider` propio (clase mínima que hereda `TimeProvider`; sin paquetes nuevos).
- Cada test siembra sus propios correos con un `SourceApp` y un `ApiClientId` de la fixture e ids propios. `ClaimBatchAsync` reclama todo lo `Queued` vencido de la base compartida, así que:
  - cada test siembra con `NextAttemptAt` en el pasado y procesa solo sus ids (`ProcessAsync(id)` directo);
  - el test de reclamo usa su propia base o verifica solo sus ids dentro del resultado.

## ⚠️ Impacto
- **Envío al menos una vez (deuda aceptada):** si el proceso cae después de que el SMTP aceptó y antes de guardar, el correo vuelve a `Queued` como huérfano y se reenvía. Registrar en servicio-correo §11 "Deuda conocida" con fecha 2026-12-14.
- **Varias instancias:** `UPDLOCK, READPAST` evita que dos workers tomen el mismo correo. Test: dos `ClaimBatchAsync` en paralelo con contextos distintos no devuelven ids en común.
- **Secretos:**
  - `Smtp:Password` solo en user-secrets o variable de entorno; `appsettings.json` lo lleva vacío;
  - nunca se registra (ni en excepciones: no loguear `SmtpOptions` entero).
- **Datos expuestos:** `LastErrorMessage` (visible en `GET` de ES-3) ahora es un texto fijo por código. El texto del servidor SMTP solo queda en `EmailAttempt.ErrorMessage` y en el log. Esto cierra el hallazgo de ES-3.
- **Sensitive:** el cuerpo se borra al quedar `Sent`/`PartiallySent`. En `Failed` se conserva para permitir `retry`.
- **Modo prueba:**
  - nunca envía a destinatarios reales cuando `TestMode:RedirectTo` tiene valor;
  - en Producción debe ir vacío: anotarlo en servicio-correo §7 en negrita;
  - el correo redirigido se distingue de uno real: `[PRUEBA] ` en el asunto y recuadro rojo/amarillo con el nombre del ambiente y los destinatarios originales;
  - test con destinatarios en To/CC/BCC → el `FakeSmtpSender` recibe solo la dirección de redirección.
- **Adjuntos `renderId` (`StorageKind.Report`):** hasta ES-5 fallan con `ATTACHMENT_UNAVAILABLE` permanente. Anotarlo.
- **Tests existentes:** el worker se registra en todos los `WebApplicationFactory`, pero no arranca porque `Smtp:Host` está vacío. No hace falta tocar `TestApiFactory` ni `DbApiFactory`; confirmar que la suite de ES-2/ES-3 sigue verde.
- **Analizadores:** `sealed`, `ConfigureAwait(false)` donde lo pida, `LoggerMessage`, `CultureInfo.InvariantCulture`. Sin supresiones en bloque.
- **MailKit 5.0.0:** los rechazos por destinatario se capturan en `SmtpSendRequest.OnRecipientNotAccepted` (en 5.0 ya no es un método de `SmtpClient`). Si no restaura o una firma no compila, informar y no cambiar de versión ni de enfoque sin decirlo.

## Restricciones
- No tocar `Domain/`, `Data/Configurations/` ni `Data/Migrations/`: no hay cambios de esquema.
- No modificar `Emails/`, `Controllers/`, `Security/` ni `Http/`.
- Versiones solo en `Directory.Packages.props`.
- No modificar archivos fuera de la tabla.

## Aceptación
- [ ] `dotnet build Mail.Services.slnx -c Release` sin advertencias; `dotnet test` en verde con 0 omitidos (LocalDB).
- [ ] `dotnet ef migrations has-pending-model-changes --project Mail.Api` → sin cambios.
- [ ] `SmtpErrorClassifierTests`: cada fila de la tabla con una excepción construida a mano, incluida una `SmtpCommandException` 421 (transitorio) y 550 (permanente), y una `InvalidOperationException` → `SMTP_ERROR` permanente.
- [ ] `RetryPolicyTests`: 1 → 1 min, 5 → 6 h, 6 → null, 0 → null.
- [ ] `TestModeRewriterTests`:
  - apagado → sin cambios;
  - activo → solo `RedirectTo`, sin CC/BCC, recortado a `MaxRecipients`;
  - `[PRUEBA] ` sin duplicar;
  - la nota contiene "CORREO DE PRUEBA", el nombre del ambiente y los originales codificados en HTML.
- [ ] `MimeMessageFactoryTests`:
  - remitente, destinatarios y asunto;
  - adjunto `Disk` en `Attachments` e inline en `LinkedResources` con su `ContentId`;
  - un archivo inexistente o `Report` lanza `AttachmentUnavailableException`.
- [ ] `SendThrottleTests`: con `MaxPerMinute = 2`, `TryAcquire` da true, true y false.
- [ ] `EmailDispatcherTests` (LocalDB):
  - `Queued` → `Sent` con destinatarios `Sent`, un `EmailAttempt` `Sent`, `SentAt` con valor y remitente del `ApiClient` (o el de `Smtp:FromAddress` si el cliente no tiene);
  - un destinatario rechazado → `PartiallySent` con ese destinatario `Rejected`;
  - excepción transitoria en el intento 1 → `Queued` con `NextAttemptAt` = ahora + 1 min (`FakeTimeProvider`) y `EmailAttempt` `TransientError`;
  - transitoria con `Attempts = 6` → `Failed`;
  - excepción no clasificada (`InvalidOperationException`) → `Failed` en el primer intento con `SMTP_ERROR`;
  - `AuthenticationException` → `Failed` en el primer intento, con `LastErrorCode = SMTP_AUTH` y `LastErrorMessage` = el mensaje público, que no contiene el texto de la excepción;
  - error de BD (no de concurrencia) al renovar el reclamo → `ProcessAsync` lanza, no se envía, queda `Sending` sin `LastErrorCode` ni intento;
  - recuperado por otra instancia entre la carga y el envío (interceptor que lo pasa a `Queued`) → no se envía, queda `Queued` y sin intento;
  - huérfano `Sending` de hace 11 min → `Queued` tras `RecoverOrphansAsync`; uno de hace 2 min no cambia;
  - dos `ClaimBatchAsync` en paralelo → sin ids en común;
  - prioridad: entre los ids del test, el `High` sale antes que el `Normal` más viejo;
  - `Sensitive` → `Body` null tras `Sent`;
  - modo prueba → el fake recibe solo la redirección, sin CC/BCC, con asunto `[PRUEBA] …`, y `TestModeActive = true`;
  - adjunto `Report` → `Failed` `ATTACHMENT_UNAVAILABLE`.
- [ ] `MailKitSmtpSenderTests` (servidor SMTP mínimo en el test): 3 correos → 1 conexión y 1 `QUIT` tras `CloseAsync`; un RCPT 550 va en `Rejected` y la conexión sigue; un 451 en `MAIL FROM` lanza para ese correo y el siguiente abre conexión nueva; `CloseAsync` sin conexión no hace nada.
- [ ] Manual con un SMTP real y el correo del desarrollador (todo en user-secrets: `Smtp:*` y `TestMode:RedirectTo`):
  - `POST /v1/emails` dirigido a direcciones de prueba → llega **solo** al correo de `TestMode:RedirectTo`, con `[PRUEBA]` en el asunto y el recuadro de ambiente y destinatarios originales; `GET` muestra `Sent`;
  - `Smtp:Password` incorrecta → `GET` muestra `Failed` con `SMTP_AUTH` y el mensaje público, sin texto del servidor.

## Links
- [[SPRINT-01]]
- [[ES-3]] ← encola los correos que este worker envía; `LastErrorMessage` saneado cierra su hallazgo
- [[ES-5]] ← layout/firma, adjuntos `renderId`
- [[ES-6]] ← métricas, `/health/ready`, limpieza
