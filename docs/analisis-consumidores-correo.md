# Análisis — cómo se envía correo hoy y qué necesita `mail-services` para reemplazarlo

Fecha: 2026-12-11 · Contexto: ES-10 · Alcance: solo el envío de correo (no se revisó el resto de cada
proyecto).

> **Actualizado 2026-12-15:** sin `Mail.Client`. Los consumidores llaman a la API directo y no esperan
> el resultado del SMTP (ADR 0005, decisión 5; guía en `servicio-correo.md` §3.1). Lo que en §6 y §7
> depende del paquete o del adaptador en ConfigServices está tachado y se conserva como historia.

Repos revisados: `ConfigServices` (librería), `Tareas_Programadas`, `PortalClientes/BACKEND`
(CustomerPortalAPI + `Shared.Infraestructure`), `CSDPortal`. Además se inventariaron las llamadas en
`Modulo_Reportes`, `CSD_Purchasing`, `Modulo_IT`, `CSD_Crm` y `Modulo_Administracion`, que también
envían por la librería.

---

## 1. Resumen

Hay **dos formas** de enviar hoy:

| Camino | Quién | Cómo |
|---|---|---|
| **A. Librería `CSD_ConfigServices.MailService`** (net48, NuGet `1.0.67-beta`) | Tareas_Programadas, CSDPortal, Modulo_Reportes, CSD_Purchasing, Modulo_IT, CSD_Crm, Modulo_Administracion | `new MailService(key, srv).SendEmail(...)` → `System.Net.Mail.SmtpClient` síncrono contra la cuenta de `dbo.ServerMail` |
| **B. `IEmailService` propio** (net10) | PortalClientes (CustomerPortalAPI) | `SmtpClient` con `SmtpSettings` de `appsettings` / variables de entorno |

**Conclusión principal:** casi todo pasa por un único punto, `MailService` de ConfigServices. Si
esa clase pasa a llamar a `mail-services` por dentro (manteniendo sus firmas), **los 7 consumidores del
camino A migran con solo actualizar el NuGet**, sin tocar su código. El camino B se migra con una
clase adaptadora de `IEmailService`. Es la ruta de transición recomendada (§7).

## 2. Camino A — `CSD_ConfigServices.MailService`

### 2.1 Firmas públicas en uso

```csharp
new MailService(string key1, int srv)              // key compartida + código de entorno (102 = Prod)
Task<bool>       SendEmail(TemplateMail template, string body, string subject, string to, string cc, string bcc, Stream file, string fileName)
Task<bool>       SendEmail(string body, string subject, string to, string cc, string bcc, Stream file, string fileName)
Task<MailResult> SendEmailDetailed(...)            // mismas dos variantes, con resultado detallado
Task<bool>       SendEmailTask(ScheduledTaskView task, Stream file, string fileName)   // Tareas
int              TimeoutMs                          // por defecto 30 000
```

En los módulos aparecen además envoltorios locales con otras formas (`SendEmail(temp.TemplateId, …)`,
`SendEmail("Autorizacion de compra", body, …)`) que terminan en estas firmas.

### 2.2 Comportamiento que hay que conservar

| Tema | Hoy |
|---|---|
| **Plantilla** | `TemplateMail` aporta destinatarios fijos (`EmailTo/Cc/Bcc`) que se **suman** a los del parámetro, y su `EmailSubject`, si no es NULL, **reemplaza** al asunto del parámetro. El cuerpo casi siempre lo arma el consumidor (Razor `ViewToHtml`, renderers propios) y lo pasa ya hecho. |
| **Búsqueda de plantilla** | Por `TemplateId` (`Find(id)`) o por **descripción** (`FirstOrDefault(e => e.Description == …)`, `GetTemplateId(nombre)`). |
| **Diseño corporativo** | Con la variante sin plantilla (`withDesign`), el cuerpo se envuelve en el HTML institucional (encabezado "LRGT", firma, pie "no responda"), salvo que el cuerpo ya contenga `HTML`. La firma es `ScheduledTaskEmailSign` o "Departamento de Sistemas". |
| **Destinatarios** | Texto separado por `;` (parser `MailAddressParser`). Una dirección ya en To no se repite en CC/BCC. Las inválidas se descartan y se informan; si no queda ninguna → `NoRecipients`. |
| **Adjunto** | Uno solo, como `Stream` + nombre. PDF (reportes Crystal) o **ZIP de evidencias** (`Global.ZipGenerator`, CRM). Si el nombre contiene `.PDF` se fuerza el MIME `application/pdf`. |
| **Resultado** | `bool` o `MailResult` (`Success`, `ErrorType`, `ErrorMessage`, `SmtpStatusCode`, `InvalidAddresses`, `FailedRecipients`, `SentTo`, `ElapsedMs`). Nunca lanza excepción. |
| **Errores** | `MailErrorType`: `InvalidConfiguration`, `NoRecipients`, `FailedRecipients`, `Timeout`, `SmtpError`, `Unknown`. Se registran en `SystemErrors` (`Specification = "Mail"`). |
| **Remitente** | Siempre la cuenta de `ServerMail` (una por entorno). |

### 2.3 Problemas actuales que `mail-services` resuelve

- **Síncrono**: el consumidor espera al SMTP (hasta 30 s). Si el SMTP falla, el correo se pierde.
- **Sin reintentos ni idempotencia**: Tareas marca `SetSendDate` pero un job repetido reenvía.
- **Sin historial**: solo se registra el error en `SystemErrors`; no hay forma de responder "¿le llegó al cliente X?".
- **Seguridad**: key de acceso **compartida y escrita en el código** (`AppValidation.Access()`), igual
  para todas las aplicaciones; contraseña SMTP en `dbo.ServerMail` con codificación reversible
  (`Security.Unencode`).
- **Modo prueba repartido**: Tareas tiene el suyo (`TestMode`); los demás módulos no tienen.
- **Diseño HTML duplicado**: `bodyMail` existe en ConfigServices y otra versión en Tareas.

## 3. Tareas_Programadas

- Envía **todo** por `MailService.SendEmailTask` (la clase propia `Class/Global/Mail.cs` con MailKit
  ya no se usa).
- Tres patrones:
  - `MassMailJobBase`: un correo **por destinatario** (SP), con el reporte Crystal de ese
    destinatario como PDF adjunto. Al final, si hay errores, envía un aviso con un PDF de errores.
  - `HtmlDigestJobBase`: **un** correo al grupo de la tarea con una tabla HTML en el cuerpo, sin
    adjunto. Plantilla del cuerpo en `ScheduledTaskEmailBody` con **marcadores `{{CLAVE}}`**
    (`TABLA`, `FILAS`, `FECHA`, `HORA`, `TAREA` + propios del job). → coincide con el formato elegido
    para `mail-services` (decisión 2).
  - `JobReport` / `JobSalesRep`: un correo con el reporte adjunto.
- **Modo prueba propio** (`App.config`: `Test:RedirectEmailTo`, `Test:MaxRecipients`): redirige To,
  **borra CC y BCC**, antepone `[PRUEBA]` al asunto y recorta destinatarios. No marca `SetSendDate`
  en prueba.
- Usa el `bool` del envío para contar enviados/fallidos y para `SetSendDate`.
- Pantalla `FrmServerMail` para editar la cuenta SMTP.

## 4. PortalClientes (CustomerPortalAPI, net10)

- `Shared.Interfaces.IEmailService.SendAsync(EmailMessage(To, Subject, HtmlBody, From?))`.
  Implementación `Shared.Infraestructure.Services.EmailService` con `SmtpClient`. Ocho casos de uso de
  Auth lo inyectan; los tests ya usan `FakeEmailService`.
- `EmailTemplateService` arma el HTML en código (bienvenida, bloqueo, recuperación, reseteo, cambios
  de cuenta) con diseño propio "NEXO" y **logo embebido como imagen inline (CID)**.
- Remitente propio: `FromName = "Customer Portal"`.
- Ya usa Serilog y `OpenTelemetry.Exporter.Prometheus.AspNetCore` beta → precedente para la
  decisión 1.
- ⚠️ Los correos de **bienvenida y reseteo llevan la contraseña en el cuerpo**.

## 5. CSDPortal

- Envía con `ConfigService.SendMail(body, subject, to, cc, file, fileName)` → `MailService.SendEmail`
  sin plantilla (notificaciones de cambio de contraseña).
- ⚠️ Igual que el portal: **"Nueva Contraseña: " + pass** en el cuerpo del correo.
- Tiene `TemplateMailsController` (CRUD de `TemplateMail`) → es la pantalla de **"Plantillas de
  Correo"** de las capturas. **CSDPortal = DataInsight** (confirmado 2026-12-11).

## 6. Qué cambia en `mail-services` (propuesta)

| # | Necesidad detectada | Propuesta | Afecta |
|---|---|---|---|
| 1 | Plantillas por id y por descripción, con destinatarios fijos y asunto que reemplaza | `EmailTemplate` con `Key` (texto), `LegacyTemplateId` (el `TemplateId` actual), `Description`, `Subject`, `Html` (opcional), `DefaultTo/Cc/Bcc`. En el pedido: `template: { key \| legacyId, data }`; destinatarios del pedido **se suman** a los de la plantilla, sin duplicar entre To/CC/BCC | Fase 1, 3, 5 |
| 2 | Cuerpo armado por el consumidor + plantilla solo para destinatarios/asunto | Permitir `template` **y** `body` juntos (hoy el contrato dice "uno de los dos"): la plantilla aporta destinatarios y asunto; `body` aporta el HTML | Fase 3 |
| 3 | Diseño corporativo + firma | `layout: "corporativo" \| "ninguno"` y `signature`. Los diseños viven en el servicio (uno solo, no dos copias) | Fase 5 |
| 4 | Logo inline (CID) del portal | Adjuntos con `inline: true` + `contentId` | Fase 5 |
| 5 | ZIP de evidencias y PDFs grandes | Además de JSON con base64, aceptar `multipart/form-data` en `POST /v1/emails` (evita +33 % del base64). Revisar `Limits:MaxAttachmentMB` con el tamaño real de los ZIP | Fase 3, 5 |
| 6 | Remitente por aplicación | `ApiClient` con `FromAddress` / `FromName` por defecto; el pedido no puede usar un remitente fuera de una lista permitida | Fase 1, 2 |
| 7 | Correos con contraseñas | `sensitive: true`: el cuerpo no se loguea, no se devuelve en `GET` y se borra al quedar `Sent`. Recomendar a los consumidores cambiar a enlaces de un solo uso (deuda de ellos) | Fase 1, 3, 6 |
| 8 | Modo prueba de Tareas | Llevar al servicio el comportamiento completo: redirigir To, **vaciar CC/BCC**, prefijo `[PRUEBA]` en el asunto, máximo de destinatarios | Fase 4 |
| 9 | `bool` / `MailResult` inmediato | El servicio responde `202` (encolado). ~~El cliente ofrece `SendAsync` (devuelve el id) y `SendAndWaitAsync(timeout)` (consulta el estado) para quien necesite el resultado real. `MailErrorType` ↔ `lastError.code`: `NoRecipients`→`EMAIL_NO_VALID_RECIPIENTS`, `FailedRecipients`→`PartiallySent`/`SMTP_REJECTED`, `Timeout`→`SMTP_TIMEOUT`, `SmtpError`→`SMTP_ERROR`, `InvalidConfiguration`→`SMTP_CONFIG`~~ El consumidor solo necesita saber que el servicio recibió el correo; el motivo de un fallo se ve en el servicio (`lastError.code`) | Fase 3, 7 |
| 10 | `srv` (código de entorno) y key compartida | Desaparecen: cada entorno tiene su instancia de `mail-services` y cada aplicación su propia API key | Fase 2, 9 |
| 11 | Pantallas de administración (plantillas y cuenta SMTP) | API de administración `/v1/admin/templates` (CRUD) con un permiso distinto al de envío, para que DataInsight siga siendo la pantalla. Cuenta SMTP: **fuera de la API** (configuración protegida del servidor); la pantalla "Cuentas de Correo" pasa a mostrar solo estado (host, puerto, salud) | Nueva fase |
| 12 | Migración de datos | Script que copia `dbo.TemplateMail` → `mail.EmailTemplate` (genera `Key` desde `Description`, guarda `LegacyTemplateId`) | Nueva fase |

## 7. Ruta de transición recomendada

1. ~~**`Mail.Client`** (net48 + net10) con la API moderna (`SendAsync`, `SendAndWaitAsync`,
   `GetStatusAsync`).~~ Reemplazado por la guía de integración (`servicio-correo.md` §3.1).
2. ~~**ConfigServices**: `MailService` mantiene sus firmas y, detrás de un interruptor de configuración
   (`Mail:UseService`), llama a `Mail.Client` en vez de a SMTP. `SendEmail` devuelve `true` cuando el
   correo queda **encolado**; `SendEmailDetailed` usa `SendAndWaitAsync` para conservar el detalle.
   → los 7 consumidores del camino A migran actualizando el NuGet, uno por uno y con vuelta atrás
   (apagar el interruptor).~~ Se replantea en ES-13: los consumidores llaman a la API directo.
3. **Tareas_Programadas**: además del NuGet, quitar `TestMode` propio (lo hace el servicio) y
   reemplazar `SetSendDate` por `Idempotency-Key` `{taskCode}:{periodo}:{destinatario}`.
4. **PortalClientes**: nueva implementación de `IEmailService` que llama directo a `/v1/emails` (una clase +
   registro en DI). El diseño NEXO puede quedarse en el portal o pasar a un `layout` del servicio.
5. **DataInsight (CSDPortal)**: `TemplateMailsController` y pantallas de plantillas contra `/v1/admin/templates`; pantalla de
   cuenta SMTP en solo lectura.
6. Retirar `dbo.ServerMail` y `dbo.TemplateMail` cuando ningún consumidor las use.

## 8. Preguntas abiertas

1. ~~¿"DataInsight" es `CSDPortal`?~~ Sí, confirmado: `TemplateMailsController` es la pantalla de plantillas.
2. Cuenta SMTP: ¿una sola por entorno basta, o hay módulos que envían desde otra cuenta?
3. Tamaño típico de los ZIP de evidencias de CRM (define `Limits:MaxAttachmentMB`).
4. ¿Los correos con contraseña se pueden cambiar a enlace de restablecimiento, o hay que soportarlos
   con `sensitive: true` por un tiempo?
