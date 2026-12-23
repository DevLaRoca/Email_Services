# Spec — ES-8: Pruebas unitarias e integración (brechas: SMTP falso y concurrencia)

**Tipo:** código · **Impacto:** medio · **Ejecutor:** implement
**Depende de:** ES-4 — worker y envío SMTP (ya en `develop`)

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
- La suite ya cubre casi todo lo que pide la fase (≈140 tests): validación (`Emails/EmailsEnqueueTests`), clasificación de errores (`Sending/SmtpErrorClassifierTests`), backoff (`Sending/RetryPolicyTests`), modo prueba (`Sending/TestModeRewriterTests`), integración con SQL Server real (LocalDB vía `LocalDbFixture`) y reclamo en paralelo a nivel de `ClaimBatchAsync` (`EmailDispatcherTests.ClaimBatch_EnParalelo_NoRepiteIds`). **No se tocan.**
- Faltan dos cosas y son las únicas de este issue:
  1. **Flujo completo**: `POST /v1/emails` → `EmailWorker` real → `MailKitSmtpSender` real → servidor SMTP falso → estado `Sent` en `GET /v1/emails/{id}`.
  2. **Dos workers en paralelo** (dos hosts sobre la misma base) con el envío SMTP real: cada correo llega **una sola vez** al SMTP falso, en varias rondas para que sea estable.
- SMTP falso: el `MiniSmtpServer` en proceso que ya existe dentro de `MailKitSmtpSenderTests` se saca a un archivo propio y se le agrega la captura de mensajes. **No** se usa smtp4dev/Papercut en Docker (decisión: Docker no corre en esta máquina y la suite debe correr con `dotnet test` sin servicios externos; el sprint lo menciona solo como opción).

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `Mail.Test/Sending/MiniSmtpServer.cs` | crear | `internal sealed class MiniSmtpServer : IAsyncDisposable`, movida **tal cual** desde la clase anidada privada de `MailKitSmtpSenderTests` (mismo comportamiento, mismas propiedades `Port`, `Connections`, `Delivered`, `Quits`, mismo `Start(rejectRcpt, failMailNumber)`), más la captura de mensajes (ver Contratos). |
| `Mail.Test/Sending/MailKitSmtpSenderTests.cs` | modificar | Quitar la clase anidada `MiniSmtpServer`; los tests usan la nueva. Ningún test cambia de comportamiento. |
| `Mail.Test/Db/DbApiFactory.cs` | modificar | Propiedad `public bool RunWorker { get; init; }` (por defecto `false`). Con `true`, `ConfigureTestServices` **no** quita `EmailWorker` (sí sigue quitando `QueueStatsRefresher` y `RetentionWorker`, y sigue registrando `FakeSmtpProbe`). Con `false`, todo igual que hoy. |
| `Mail.Test/Sending/SendingPipelineTests.cs` | crear | `[Collection("db")]`, tests del flujo completo y de concurrencia (ver Aceptación). Cada test usa su **propia base** (`LocalDbFixture` nueva + `InitializeAsync`, mismo patrón que `OwnDbAsync()` de `Observability/HealthReadyTests.cs`) para no ver correos de otros tests; `Assert.SkipUnless(own.Available, "LocalDB no disponible")`. |
| `docs/context/architecture-context.md` | modificar | Línea de tests: `MiniSmtpServer` (SMTP falso en proceso, captura mensajes) y `DbApiFactory { RunWorker = true }` para pruebas del flujo completo. |
| `docs/plan-implementacion-correo.md` | modificar | Fase 8 punto 2: SMTP falso en proceso (`MiniSmtpServer`) en lugar de smtp4dev/Papercut en Docker, y LocalDB en lugar de Testcontainers; una línea con el motivo. |

## Contratos
```csharp
// Mail.Test/Sending/MiniSmtpServer.cs — agregado a lo existente
internal sealed record SmtpCapture(string MailFrom, IReadOnlyList<string> Recipients, string? Subject);

public IReadOnlyList<SmtpCapture> Messages { get; }   // copia instantánea, segura entre hilos (lock)
```
- Por transacción: `MailFrom` = dirección entre `<>` de `MAIL FROM`; `Recipients` = cada `RCPT TO` **aceptado** (sin los rechazados por `rejectRcpt`); `Subject` = valor de la primera línea del bloque `DATA` que empiece con `Subject:` (sin decodificar; los tests usan asuntos ASCII). Se agrega a `Messages` cuando el `DATA` termina en `.`, junto con el `Interlocked.Increment(ref delivered)` que ya existe. `RSET` y un `MAIL FROM` nuevo reinician la transacción.

```csharp
// Mail.Test/Db/DbApiFactory.cs
public bool RunWorker { get; init; }
```

### Configuración de los hosts con worker
Pasar en el diccionario `settings` de `DbApiFactory` (se aplica después de los valores fijos, así que los pisa):

| Clave | Valor | Por qué |
|---|---|---|
| `Sending:Enabled` | `true` | El factory lo apaga por defecto. |
| `Smtp:Host` / `Smtp:Port` | `127.0.0.1` / `server.Port` | SMTP falso. |
| `Smtp:Security` | `None` | `MiniSmtpServer` no tiene TLS. |
| `Smtp:User` / `Smtp:Password` | `""` / `""` | El host corre en Development y carga los user-secrets del desarrollador: con usuario, MailKit intentaría AUTH y el servidor falso no lo soporta. |
| `Smtp:FromAddress` | `no-reply@dominio.com` | Las keys de prueba no tienen remitente propio. |
| `Smtp:TimeoutMs` | `5000` | |
| `TestMode:RedirectTo` | `""` | Que un user-secret no active el modo prueba (cambiaría destinatarios y asunto). |
| `Sending:PollIntervalSeconds` | `1` | Mínimo del worker. |
| `Sending:BatchSize` | `5` | Lotes chicos: obliga a varias rondas de reclamo y a que los dos workers compitan. |
| `Sending:MaxPerMinute` | `10000` | Que el throttle no frene la prueba. |

Arrancar el host (y su worker) con `factory.CreateClient()` o accediendo a `factory.Services`.

## ⚠️ Impacto
- **`DbApiFactory` es compartido** por los tests de BD (`Emails/`, `Observability/`, …). El cambio es aditivo (`RunWorker` en `false` = comportamiento actual). Ningún test existente se modifica.
- **Nunca el SMTP real:** todo host con `RunWorker = true` debe apuntar a `MiniSmtpServer` y vaciar `Smtp:User`/`Smtp:Password` (user-secrets del desarrollador). Un olvido manda correos de prueba por el SMTP de la empresa.
- **Flakiness:** los tests esperan con sondeo (cada 200 ms, tope 60 s) hasta que la base tenga todos los correos en un estado final; nunca `Task.Delay` fijo como sincronización. El tope corta con un mensaje que diga cuántos quedaron en cada estado.
- **Duración:** el test de concurrencia hace 3 rondas × 30 correos; con lotes de 5 y sondeo de 1 s debería terminar en pocos segundos por ronda. Si supera ~30 s en total, reducir a 20 correos por ronda y anotarlo.
- Sin cambios en `Mail.Api`. Si un test destapa un bug real del worker (correo duplicado), **no** se corrige aquí: se reporta con el test en rojo y se abre issue.

## Restricciones
- Solo `Mail.Test` y los dos docs de la tabla. No tocar `Mail.Api` ni otros tests.
- `MiniSmtpServer` sigue sin TLS, AUTH ni PIPELINING.
- Sin `Thread.Sleep`; esperas con `Task.Delay(…, TestContext.Current.CancellationToken)` solo dentro del bucle de sondeo.
- Nombres de tests en el estilo del proyecto (`Accion_Resultado` en español).
- No modificar archivos fuera de la tabla.

## Aceptación
- [ ] `dotnet build Mail.Services.slnx -c Release` sin advertencias. `dotnet test -c Release` en verde con 0 omitidos (LocalDB disponible).
- [ ] `MailKitSmtpSenderTests` pasa igual que antes usando el `MiniSmtpServer` compartido.
- [ ] `SendingPipelineTests.Post_ElWorkerLoEnviaPorSmtp_YQuedaSent`: un host con worker; `POST /v1/emails` (key `TestApiFactory.SendKey`, `to` `a@x.com`, `cc` `b@x.com`, asunto `Prueba ES-8`) → `202`; sondeo de `GET /v1/emails/{id}` hasta `Sent`; el servidor tiene **1** mensaje con `Subject` `Prueba ES-8`, `MailFrom` `no-reply@dominio.com` y destinatarios `a@x.com` y `b@x.com`; el `GET` muestra `sentTo` con las dos direcciones.
- [ ] `SendingPipelineTests.DestinatarioRechazado_QuedaPartiallySent`: `MiniSmtpServer.Start(rejectRcpt: "malo@x.com")`; `to` `a@x.com` y `malo@x.com` → estado final `PartiallySent`, `failedRecipients` contiene `malo@x.com`, el servidor recibió 1 mensaje solo para `a@x.com`.
- [ ] `SendingPipelineTests.DosWorkers_EnParalelo_NoDuplicanEnvios`: una base y un `MiniSmtpServer`; **3 rondas**. En cada ronda: encolar 30 correos con asunto único (`Ronda {r} Correo {i:000}`, `to` `a@x.com`) por `POST /v1/emails` desde un `DbApiFactory` **sin** worker sobre la misma base (así quedan con destinatarios y todo lo que arma la API), **antes** de arrancar los hosts con worker de esa ronda; arrancar dos `DbApiFactory { RunWorker = true }` sobre la misma cadena de conexión a la vez (`Task.WhenAll`); sondear hasta que los 30 estén `Sent`; detener ambos hosts (`DisposeAsync`). Al final: `Messages` tiene 90 mensajes y 90 `Subject` distintos (ninguno repetido) y la base no tiene correos en `Queued` ni `Sending`.
- [ ] Ningún test de la suite existente cambió (solo el movimiento de `MiniSmtpServer`).
- [ ] Ejecutado 3 veces seguidas `dotnet test -c Release --filter-class *SendingPipelineTests*` (o el filtro equivalente de Microsoft.Testing.Platform) sin fallos.

## Links
- [[SPRINT-01]]
- [[ES-4]] ← depende de (worker y envío SMTP)
