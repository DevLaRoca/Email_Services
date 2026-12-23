# `mail-services` — servicio de correo

Estado: **1.0.0 — listo para instalar**. Cumple el [estándar de servicio](estandar-servicio.md). Decisiones de diseño:
[ADR 0002](adr/0002-correo-asincrono-outbox.md), [ADR 0005](adr/0005-decisiones-implementacion-correo.md).
Uso actual y transición: [análisis de consumidores](analisis-consumidores-correo.md).

---

## 1. Qué hace y qué no hace

**Hace:**
- Recibe pedidos de correo por HTTP, los guarda en una cola persistente y responde de inmediato.
- Envía por SMTP en segundo plano, con reintentos ante errores transitorios.
- Guarda el estado y el resultado de cada correo y de cada destinatario.
- Aplica el modo prueba del entorno (redirección, máximo de destinatarios).
- Renderiza plantillas simples (asunto y cuerpo con datos).
- Adjunta archivos de File Service (por `fileId`) o enviados en base64.

**No hace:**
- Decidir **a quién** se envía (eso es negocio del consumidor: SP de destinatarios, etc.).
- Generar reportes.
- Marketing masivo (campañas, bajas, tracking de aperturas). Si aparece esa necesidad, se evalúa
  un proveedor externo.
- Ofrecer un paquete cliente: no hay paquete NuGet; los consumidores llaman a la API directo (§3.1).

## 2. Consumidores

Consumidores previstos (hoy envían por SMTP directo; ver [análisis](analisis-consumidores-correo.md)).
"Desde" se completa al conectar cada uno.

| Aplicación | Uso | Vía de migración | Desde |
|---|---|---|---|
| Tareas_Programadas (`csd-scheduler`) | reportes masivos con PDF, resúmenes HTML, avisos de errores | llamada directa a `/v1/emails` + idempotencia; quitar `TestMode` propio | — |
| DataInsight (`CSDPortal`) | notificaciones de cuenta; **administra plantillas** | llamada directa a `/v1/emails`; pantallas contra `/v1/admin/*` | — |
| PortalClientes (CustomerPortalAPI) | bienvenida, bloqueos, recuperación de contraseña | adaptador de `IEmailService` que llama directo a `/v1/emails` | — |
| Modulo_Reportes | CRM (reclamos, incidentes, leads con ZIP de evidencias), tickets | llamada directa a `/v1/emails` | — |
| CSD_Purchasing | autorizaciones de compra | llamada directa a `/v1/emails` | — |
| Modulo_IT | tickets | llamada directa a `/v1/emails` | — |
| CSD_Crm | notificaciones CRM | llamada directa a `/v1/emails` | — |
| Modulo_Administracion | verificación de datos de empleados | llamada directa a `/v1/emails` | — |

## 3. API v1

Todas las llamadas llevan `X-Api-Key` y, opcionalmente, `X-Correlation-Id`.

### `POST /v1/emails` — encolar un correo

Header obligatorio: `Idempotency-Key: <texto único por correo lógico>`.

```json
{
  "to":  ["cliente@dominio.com"],
  "cc":  [],
  "bcc": [],
  "subject": "Estado de cuenta noviembre",
  "body": { "html": "<p>Adjunto su estado de cuenta.</p>" },
  "template": null,
  "attachments": [
    { "fileId": "7f0c1e2a-4b5d-4c6e-8f90-a1b2c3d4e5f6", "fileName": "EstadoCuenta.pdf" },
    { "fileName": "nota.txt", "contentType": "text/plain", "contentBase64": "SG9sYQ==" }
  ],
  "priority": "normal",
  "layout": "corporativo",
  "signature": "Departamento de Sistemas",
  "sensitive": false,
  "metadata": { "taskCode": "57", "customer": "C00123" }
}
```

- `body`, `template` o **ambos**. Plantilla: `{ "key": "estado-cuenta", "data": { … } }` o
  `{ "legacyId": 12 }` (el `TemplateId` de `dbo.TemplateMail`). La plantilla aporta destinatarios
  por defecto (se **suman** a los del pedido, sin repetir una dirección entre To/CC/BCC) y asunto
  (si lo tiene, reemplaza al del pedido, como hoy). Su cuerpo usa marcadores `{{CLAVE}}`; si viene
  `body`, se usa `body`.
- `layout`: `corporativo` (por defecto: barra "LRGT", caja blanca, firma y pie "no responda") o `ninguno` (el cuerpo sale tal cual).
  El diseño se aplica al enviar; `body` se guarda sin diseño. No hay heurística de "ya es HTML completo": quien manda un documento HTML completo debe usar `ninguno`.
- `signature`: omitida → `Layout:DefaultSignature` ("Departamento de Sistemas"); vacía o de 1 carácter → sin bloque de firma;
  otro texto → esa firma, codificada como HTML.
- `sensitive: true` para correos con datos confidenciales (p. ej. contraseñas): el cuerpo no se
  loguea, no se devuelve en `GET` y se borra al quedar `Sent`.
- Adjuntos inline: `{ "fileName": "logo.png", "contentBase64": "…", "inline": true, "contentId": "logo" }`
  y en el HTML `<img src="cid:logo">`.
- Remitente: el `FromAddress` / `FromName` configurado para la aplicación (API key).
- Cada adjunto lleva exactamente uno de `fileId` (archivo en File Service) o `contentBase64`; ambos o ninguno da `400 EMAIL_ATTACHMENT_INVALID`.
  El base64 admite hasta `FileService:MaxUploadMB` (10 MB) por archivo; mail-services lo sube a File Service al aceptar el correo. Los tipos aceptados los decide File Service
  (por defecto pdf, png, jpg, gif, webp, tif, txt, csv, xlsx, xls, docx, doc, rtf, zip, xml y json); sin `contentType` se infiere por la extensión y una extensión desconocida se sube como `application/octet-stream`.
  `fileName` es obligatorio con base64; con `fileId` es opcional (se usa el de File Service). `renderId` y `multipart/form-data` ya no existen (`multipart` responde `415`).
- Con `fileId`, el productor del archivo da antes un grant de lectura de 7 días a `mail-service`; mail-services valida cada `fileId` al aceptar
  (`GET /v1/files/{id}/access?app={sourceApp}`, sin descargar) y guarda tamaño, sha256 y vencimiento. El archivo se descarga al enviar y se verifica su sha256.
  Si el grant vence antes de un reenvío manual, el reenvío falla con `ATTACHMENT_FORBIDDEN`.
- `metadata` es libre y se puede buscar después (sirve para responder "¿le llegó al cliente X?").

Respuestas:

| Código | Cuándo | Cuerpo |
|---|---|---|
| `202 Accepted` | encolado | `{ "id": "…", "status": "Queued" }` |
| `200 OK` | misma `Idempotency-Key` ya recibida | el correo existente, sin duplicar |
| `400` | validación (`EMAIL_NO_RECIPIENTS`, `EMAIL_ATTACHMENT_TOO_LARGE`, `TEMPLATE_NOT_FOUND`, `TEMPLATE_DATA_MISSING`, …) | problem+json |
| `401/403` | key inválida / sin permiso | problem+json |
| `400` adjuntos | `ATTACHMENT_NOT_FOUND`, `ATTACHMENT_FORBIDDEN`, `ATTACHMENT_EXPIRED`, `EMAIL_ATTACHMENT_EXPIRES_TOO_SOON` | problem+json |
| `503` | cola o BD no disponibles, o File Service no disponible (`FILE_SERVICE_UNAVAILABLE`, con `Retry-After`) | problem+json — el cliente reintenta |

Las direcciones con formato inválido **no** rechazan el pedido entero: se descartan, se informan
en el estado (`invalidAddresses`) y se envía al resto, como hace hoy `MailResult`. Si no queda
ninguna válida → `400 EMAIL_NO_VALID_RECIPIENTS`.

### `GET /v1/emails/{id}` — estado

```json
{
  "id": "…",
  "status": "Sent",
  "sourceApp": "tareas-programadas",
  "createdAt": "2026-11-30T07:00:01Z",
  "sentAt": "2026-11-30T07:00:04Z",
  "attempts": 1,
  "sentTo": ["cliente@dominio.com"],
  "invalidAddresses": [],
  "failedRecipients": [],
  "lastError": null,
  "testMode": { "active": false }
}
```

Estados: `Queued → Sending → Sent | PartiallySent | Failed | Cancelled`. Un `Failed` lleva
`lastError.code` (`SMTP_TIMEOUT`, `SMTP_AUTH`, `SMTP_REJECTED`, `ATTACHMENT_UNAVAILABLE`, …),
equivalente al `MailErrorType` actual de la librería.

### Errores genéricos (problem+json)

Toda respuesta de error es `application/problem+json` con `code` y `correlationId`.

| `code` | HTTP | Cuándo |
|---|---|---|
| `AUTH_INVALID_KEY` | 401 | `X-Api-Key` ausente, inexistente, inactiva o vencida (misma respuesta en todos los casos) |
| `AUTH_FORBIDDEN` | 403 | key válida sin el permiso necesario |
| `NOT_FOUND` | 404 | ruta o recurso inexistente |
| `VALIDATION_FAILED` | 400 | validación genérica de model binding |
| `INTERNAL_ERROR` | 500 | error no controlado (sin detalles internos en el cuerpo) |
| `RATE_LIMITED` | 429 | demasiadas solicitudes desde la misma IP (header `Retry-After: 60`) |
| `EMAIL_INVALID_STATE` | 409 | `retry` de un correo que no está `Failed` o `cancel` de uno que no está `Queued` (extensión `status`) |
| `IDEMPOTENCY_KEY_REQUIRED` | 400 | falta el header `Idempotency-Key` |
| `EMAIL_NO_RECIPIENTS` | 400 | ni el pedido ni la plantilla traen destinatarios |
| `EMAIL_NO_VALID_RECIPIENTS` | 400 | ningún destinatario es válido (extensión `invalidAddresses`) |
| `EMAIL_SUBJECT_REQUIRED` | 400 | sin asunto (ni del pedido ni de la plantilla) |
| `EMAIL_BODY_REQUIRED` | 400 | sin `body.html` ni plantilla con HTML |
| `EMAIL_ATTACHMENT_INVALID` | 400 | adjunto con cero o dos fuentes, base64 inválido o vacío, nombre vacío/largo, `inline` sin `contentId`, o File Service rechazó el archivo (tipo, contenido o antivirus; sin el motivo) |
| `EMAIL_ATTACHMENT_TOO_LARGE` | 400 | los adjuntos superan `Limits:MaxAttachmentMB`, o un archivo base64 supera `FileService:MaxUploadMB` |
| `TEMPLATE_NOT_FOUND` | 400 | plantilla inexistente o inactiva |
| `TEMPLATE_DATA_MISSING` | 400 | faltan datos `{{CLAVE}}` (extensión `missingKeys`) |

El contrato interactivo se ve en `/scalar` (solo en Development).

### Visibilidad

- Una key sin `admin` solo ve los correos de su `SourceApp`; un `id` ajeno responde `404`. Con `admin` se ven todos.
- Exceder el tamaño máximo del request responde `413` (`HTTP_413`).

### `GET /v1/emails` — búsqueda

Parámetros: `sourceApp`, `status`, `from`, `to` (filtran `createdAt`: `>= from`, `< to`; sin `from` = últimos 30 días), `page` (≥ 1, por defecto 1), `pageSize` (1–100, por defecto 50) y hasta 5 filtros `metadata.{clave}={valor}`. Un `sourceApp` ajeno sin `admin` responde `403`.

```json
{ "items": [ { "id": "…", "status": "Queued", "sourceApp": "…", "subject": "…", "createdAt": "…Z", "sentAt": null, "metadata": { "taskCode": 57 } } ],
  "page": 1, "pageSize": 50, "total": 1 }
```

El asunto de un correo `sensitive` se muestra como `(confidencial)`. Orden: `createdAt` descendente.

### Otros

| Endpoint | Para |
|---|---|
| `POST /v1/emails/{id}/retry` | reintentar a mano un `Failed`; si su contenido ya se borró por retención responde 409 `EMAIL_PURGED` |
| `POST /v1/emails/{id}/cancel` | cancelar uno todavía `Queued` |
| `GET /v1/whoami` | devuelve la `SourceApp` y permisos de la key (permiso `send`); sirve para probar una key |
| `GET /health/live` | el proceso responde |
| `GET /health/ready` | salud: checks `database`, `smtp` (prueba cacheada 30 s), y `queue` (más `fileservice`); JSON del estándar (`status`, `checks.*.status/ms/error`, `queue.oldestPendingSeconds`, `version`); 200 si todo sano, 503 si algo falla. Anónimo, con el límite por IP de `RateLimit:PerIpPerMinute`: `error` trae texto fijo (en `smtp`, `código: mensaje`, ej. `SMTP_AUTH: Error de autenticación…`); el detalle está en Seq |
| `GET /docs/` | documentación técnica (sitio estático Astro/Starlight). Anónimo y sin límite por IP |
| `GET /metrics` | métricas `mail_*` y HTTP para Prometheus. Anónimo, con el límite por IP de `RateLimit:PerIpPerMinute` |

### Administración (permiso `admin`, lo usa DataInsight)

| Endpoint | Para |
|---|---|
| `GET /v1/admin/templates`, `GET /v1/admin/templates/{key}` | listar / ver plantillas |
| `POST /v1/admin/templates`, `PUT /v1/admin/templates/{key}` | crear / modificar |
| `DELETE /v1/admin/templates/{key}` | desactivar (borrado lógico) |
| `GET /v1/admin/smtp/status` | host, puerto, cuenta y salud del SMTP — **nunca la contraseña** |

La cuenta SMTP no se modifica por API: se configura en el servidor (§7).

### 3.1 Cómo integrarse (consumidores)

`mail-services` **no tiene paquete cliente** (ADR 0005, decisión 5): cada aplicación llama a la API con su propio `HttpClient`. El consumidor manda el correo y le basta saber que el servicio lo **recibió** o lo **rechazó**. Enviar, reintentar contra el SMTP y averiguar por qué no salió un correo es trabajo del servicio, no del consumidor.

**1. Regla de oro.** Recibido (`202`/`200`) = el correo es responsabilidad de `mail-services`. El consumidor no espera a que salga, no consulta `GET /v1/emails/{id}` para decidir qué hacer y no vuelve a mandarlo. Ese endpoint es para soporte e historial.

**2. Qué mandar.** `POST /v1/emails` con:

| Header | Obligatorio | Qué lleva |
|---|---|---|
| `X-Api-Key` | sí | La key de **esa** aplicación (una por aplicación, §7). Va en la configuración del servidor, nunca en el código. |
| `Idempotency-Key` | sí | Texto único por correo lógico (§4). Si el job o el usuario repite la llamada, el servicio no duplica el correo. |
| `X-Correlation-Id` | no | El id de la petición del usuario o del job. Sirve para seguir el rastro en Seq. Formato `[A-Za-z0-9._:-]{1,64}`; si falta o no cumple, el servicio genera uno. |

JSON. Adjuntos grandes: súbalos a File Service y mande su `fileId` (§3).

**3. Qué significa cada respuesta y qué hace el consumidor.**

| Respuesta | Significado | Qué hace el consumidor |
|---|---|---|
| `202` | Recibido y encolado | Nada más. Guarda el `id` si quiere referenciarlo. |
| `200` | Ya se había recibido (misma `Idempotency-Key`) | Igual que `202`. No es un duplicado. |
| `400` | El pedido está mal: sin destinatarios válidos, sin asunto o cuerpo, adjunto inválido, plantilla inexistente… | Es un error de la aplicación: registra el `code` y el `correlationId` del problem+json y muestra el error. No reintenta sin corregir el pedido. |
| `401` / `403` | Key inválida o sin permiso | Error de configuración: registra y avisa. |
| `413` | El pedido supera el tamaño máximo | Igual que `400`. |
| `429`, `5xx`, timeout, sin conexión | El servicio no está disponible | Registra el fallo y muestra un error visible (en un job de Hangfire, el job falla). **No** reintenta en un bucle propio y **no** envía por SMTP local. |

**4. Timeout.** 10 s por llamada (estándar §6). Recibir un correo no tarda más; si tarda, el servicio está caído.

**5. Jobs programados.** Si un job falla porque el servicio no está disponible, el reintento es el de Hangfire (el job completo). La `Idempotency-Key` evita correos duplicados aunque el job corra dos veces.

**6. Direcciones.** Cada elemento de `to`, `cc` y `bcc` puede traer varias separadas por `;` o `,`. El consumidor no valida el formato: el servicio descarta las inválidas y las deja en `invalidAddresses` del historial. Si no queda ninguna válida responde `400 EMAIL_NO_VALID_RECIPIENTS`.

**7. Ejemplo `net10.0`** (`IHttpClientFactory`).

```csharp
// Program.cs
builder.Services.AddHttpClient("mail-services", (sp, http) =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    http.BaseAddress = new Uri(config["CsdMail:BaseUrl"]!);   // p. ej. http://mail.csd.interno:5080/
    http.DefaultRequestHeaders.Add("X-Api-Key", config["CsdMail:ApiKey"]);
    http.Timeout = TimeSpan.FromSeconds(10);
});

// Donde se envía el correo
public async Task<Guid> EnviarAsync(string idempotencyKey, string? correlationId, CancellationToken ct)
{
    var http = httpClientFactory.CreateClient("mail-services");
    using var request = new HttpRequestMessage(HttpMethod.Post, "v1/emails")
    {
        Content = JsonContent.Create(new
        {
            to = new[] { "cliente@dominio.com" },
            subject = "Estado de cuenta noviembre",
            body = new { html = "<p>Adjunto su estado de cuenta.</p>" },
            metadata = new { taskCode = "57", customer = "C00123" },
        }),
    };
    request.Headers.Add("Idempotency-Key", idempotencyKey);
    if (correlationId is not null)
    {
        request.Headers.Add("X-Correlation-Id", correlationId);
    }

    using var response = await http.SendAsync(request, ct);
    if (response.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.OK)
    {
        var accepted = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        return accepted.GetProperty("id").GetGuid();               // recibido: nada más que hacer
    }

    var problem = await response.Content.ReadAsStringAsync(ct);    // problem+json: code y correlationId
    logger.LogError("mail-services rechazó el correo: {Status} {Problem}", (int)response.StatusCode, problem);
    throw new InvalidOperationException($"No se pudo enviar el correo ({(int)response.StatusCode}).");
}
```

Una excepción de `SendAsync` (timeout, sin conexión) también termina como error visible; no se reintenta.

**8. Ejemplo `net48` / ASP.NET MVC.** Un solo `HttpClient` estático por aplicación. Cada `await` lleva `ConfigureAwait(false)` y no se usa `.Result` ni `.Wait()`: en MVC bloquean el hilo de la petición. El ejemplo serializa con Newtonsoft.Json; sirve cualquier serializador que dé el mismo JSON.

```csharp
private static readonly HttpClient MailHttp = CrearCliente();

private static HttpClient CrearCliente()
{
    var http = new HttpClient
    {
        BaseAddress = new Uri(ConfigurationManager.AppSettings["CsdMail:BaseUrl"]),
        Timeout = TimeSpan.FromSeconds(10),
    };
    http.DefaultRequestHeaders.Add("X-Api-Key", ConfigurationManager.AppSettings["CsdMail:ApiKey"]);
    return http;
}

public static async Task<Guid> EnviarAsync(string idempotencyKey, string correlationId)
{
    var json = JsonConvert.SerializeObject(new
    {
        to = new[] { "cliente@dominio.com" },
        subject = "Estado de cuenta noviembre",
        body = new { html = "<p>Adjunto su estado de cuenta.</p>" },
    });

    using (var request = new HttpRequestMessage(HttpMethod.Post, "v1/emails"))
    {
        request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        request.Headers.Add("Idempotency-Key", idempotencyKey);
        request.Headers.Add("X-Correlation-Id", correlationId);

        using (var response = await MailHttp.SendAsync(request).ConfigureAwait(false))
        {
            var body = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Accepted || response.StatusCode == HttpStatusCode.OK)
            {
                return Guid.Parse((string)JObject.Parse(body)["id"]);   // recibido: nada más que hacer
            }

            throw new InvalidOperationException("mail-services rechazó el correo: " + (int)response.StatusCode + " " + body);
        }
    }
}
```

**9. Qué no hacer.**
- Reintentar en un bucle propio ni lanzar el mismo correo otra vez con otra `Idempotency-Key`.
- Consultar el estado en bucle esperando `Sent`.
- Enviar por SMTP propio cuando el servicio falla.
- Compartir una API key entre aplicaciones o ponerla en el código.
- Validar direcciones o armar el diseño, la firma o el modo prueba: eso lo hace el servicio.

**10. Dónde ver por qué no salió un correo.** Siempre en el servicio: `GET /v1/emails/{id}` (estado y `lastError.code`), `GET /v1/emails?metadata.…` para buscar por dato de negocio, Seq por `correlationId`, `/metrics`, `/health/ready` y el runbook (§10).

## 4. Idempotencia

`Idempotency-Key` es única por `SourceApp`. Formato recomendado para el scheduler:
`{taskCode}:{periodo}:{destinatario}` — por ejemplo `57:2026-W48:C00123`. Así, si el job se
reintenta o se ejecuta dos veces, el cliente C00123 recibe **un** correo esa semana. Esto resuelve
el problema de duplicados documentado en `EVALUACION_ARQUITECTURA.md` §1.3.

## 5. Modelo de datos (esquema `mail` en la base DataInsight; pruebas: `Test_DataInsight`)

| Tabla | Contenido |
|---|---|
| `EmailMessage` | id, sourceApp, idempotencyKey (único con sourceApp), templateId, subject, body, layout, signature, sensitive, status, priority, createdAt, nextAttemptAt, attempts, sentAt, correlationId, metadata (JSON) |
| `EmailRecipient` | messageId, address, kind (to/cc/bcc), status (Pending/Sent/Invalid/Rejected), smtpStatus |
| `EmailAttachment` | messageId, fileName, contentType, size, inline, contentId, `fileId` de File Service, sha256 y vencimiento |
| `EmailAttempt` | messageId, startedAt, elapsedMs, result, errorCode, errorMessage |
| `EmailTemplate` | id, key (único), legacyTemplateId, description, subject, html, defaultTo, defaultCc, defaultBcc, active, updatedAt, updatedBy |
| `ApiClient` | sourceApp, keyHash, permisos (`send` / `admin`), fromAddress, fromName, activo, límites |

mail-services no guarda archivos: los adjuntos base64 se suben a File Service y la tabla solo guarda la referencia. `EmailTemplate` se puebla migrando `dbo.TemplateMail` (misma base).
El usuario del servicio solo tiene permisos sobre el esquema `mail`. Scripts: `database/mail/`.

Retención: cuerpo 30 días y adjuntos marcados como purgados (`PurgedAt`; el archivo lo retiene File Service); metadatos y estados 1 año.

## 6. Envío y reintentos

- Worker (dentro del mismo servicio) toma lotes de `Queued` con `nextAttemptAt <= ahora` con bloqueo de fila
  (`UPDLOCK, READPAST`), `high` primero; varias instancias no duplican. Solo arranca con `Smtp:Host` configurado.
- Al arrancar y luego cada `Sending:OrphanMinutes`, los `Sending` con más de ese tiempo vuelven a `Queued`.
- Una conexión SMTP por lote: se reusa entre los correos del lote y se cierra al terminarlo. Un error descarta la
  conexión y queda registrado solo en el correo que lo provocó (`EmailAttempt` y log con su `EmailId`); el siguiente
  correo abre una conexión nueva.
- Errores **transitorios** (timeout, conexión, 4xx SMTP temporales): reintento a 1 min, 5 min,
  30 min, 2 h, 6 h → después `Failed`. Máximo 6 intentos (el intento 1 falla → 1 min; el 5 → 6 h; el 6 → `Failed`).
- Errores **permanentes** (autenticación, dirección rechazada 5xx, adjunto inexistente, configuración, error no clasificado):
  `Failed` sin reintento.
- Límite de envíos por minuto configurable (`Sending:MaxPerMinute`), para no ser bloqueados por el servidor SMTP.
- Prioridad `high` se procesa antes (alertas operativas).
- Entrega **al menos una vez**: si el proceso cae después de que el SMTP aceptó y antes de guardar, el correo se reenvía.
- Estado final `Sent`, `PartiallySent` (algún destinatario rechazado) o `Failed`. Cada intento queda en `EmailAttempt`.
- El cuerpo de un correo `sensitive` se borra al quedar `Sent` o `PartiallySent`; en `Failed` se conserva para `retry`.
- Remitente: el del `ApiClient`; si no tiene, `Smtp:FromAddress`/`Smtp:FromName`.
- Adjuntos `fileId`: el worker descarga cada archivo una vez por lote a un temporal, verifica el sha256 y lo borra al terminar. File Service caído o mal configurado: `ATTACHMENT_UNAVAILABLE` transitorio (se reintenta); `ATTACHMENT_NOT_FOUND`, `ATTACHMENT_EXPIRED` y `ATTACHMENT_FORBIDDEN` permanentes; sha256 distinto: `ATTACHMENT_CORRUPT` permanente.

**Modo prueba** (`TestMode:RedirectTo` con valor): el correo va solo a esas direcciones (máximo `TestMode:MaxRecipients`),
sin CC ni BCC, con `[PRUEBA] ` en el asunto y un recuadro con el ambiente y los destinatarios originales.

**Códigos de error** (`LastErrorMessage` es el mensaje público; el detalle del servidor solo queda en `EmailAttempt.ErrorMessage` y en el log):

| Código | Reintento | Mensaje público |
|---|---|---|
| `SMTP_TIMEOUT` | sí | Tiempo de espera agotado con el servidor de correo |
| `SMTP_CONNECTION` | sí | No se pudo conectar con el servidor de correo |
| `SMTP_TEMPORARY` | sí | El servidor de correo rechazó temporalmente el envío |
| `SMTP_ERROR` | no | Error al enviar el correo |
| `SMTP_AUTH` | no | Error de autenticación con el servidor de correo |
| `SMTP_REJECTED` | no | El servidor de correo rechazó el mensaje o sus destinatarios |
| `SMTP_CONFIG` | no | Configuración de envío inválida |
| `ATTACHMENT_UNAVAILABLE` | no | Un adjunto no está disponible |

## 7. Configuración

| Clave | Ejemplo | Nota |
|---|---|---|
| `Smtp:Host`, `Smtp:Port`, `Smtp:User`, `Smtp:Password` | | `Host` vacío = el worker no arranca; `Password` solo en user-secrets o variable de entorno, nunca en git |
| `Smtp:Security` | `Auto` | `Auto`, `StartTls`, `SslOnConnect` o `None` |
| `Smtp:TimeoutMs` | 30000 | igual al actual `MailConfig.DefaultTimeoutMs` |
| `Smtp:FromAddress`, `Smtp:FromName` | | remitente por defecto si el `ApiClient` no tiene |
| `Sending:Enabled` | true | `false` apaga el worker |
| `Sending:MaxPerMinute` | 120 | límite **global entre todas las instancias**, contado en SQL al reclamar el lote (envíos en curso + intentos de los últimos 60 s); poner el mismo valor en todos los nodos; ≤ 0 = sin límite |
| `Sending:BatchSize` | 20 | |
| `Sending:PollIntervalSeconds` | 5 | espera con la cola vacía |
| `Sending:OrphanMinutes` | 10 | un `Sending` más viejo vuelve a `Queued` (al arrancar y cada ese intervalo) |
| `Limits:MaxAttachmentMB` | 15 | total por correo (revisar con el tamaño real de los ZIP de evidencias de CRM). Fija el tope del cuerpo del pedido (x 1.4 + 2 MB) en Kestrel y en IIS; en IIS rige además `maxAllowedContentLength` del `web.config` (30 000 000 bytes): con más de 19 MB hay que subirlo |
| `Limits:MaxIdempotencyKeyLength` | 200 | largo máximo de `Idempotency-Key` |
| `RateLimit:PerIpPerMinute` | 600 | límite por IP y minuto, **por instancia** (≤ 0 = sin límite); con balanceador hay que configurar `ReverseProxy`, si no todas las llamadas comparten IP |
| `ReverseProxy:KnownProxies`, `ReverseProxy:KnownNetworks` | `[]` | IP exactas y CIDR del balanceador; con valores se habilita `ForwardedHeaders` (`X-Forwarded-For`/`Proto`, un salto) y la restricción por IP, el rate limit y los logs ven la IP real del cliente. Vacías = no se procesan. Un valor inválido corta el arranque. En `KnownNetworks` el prefijo mínimo es `/16` en IPv4 y `/48` en IPv6; una red más amplia también corta el arranque |
| `TestMode:RedirectTo` | `qa@…` | **vacío en Producción** (con valor, todo correo se redirige) — reemplaza `Test:RedirectEmailTo` del `App.config` de Tareas; varias direcciones separadas por `;` |
| `TestMode:MaxRecipients` | 3 | máximo de direcciones de `RedirectTo` que se usan |
| `FileService:BaseUrl`, `FileService:ApiKey` | `http://ADFS-SERVER:5090`, `dpapi:…` | URL y key de File Service; obligatorias en Production. Vacía en otros ambientes: el check `fileservice` queda `Degraded` y todo `fileId` da `503` |
| `FileService:AccessTimeoutSeconds`, `FileService:DownloadTimeoutSeconds`, `FileService:UploadTimeoutSeconds`, `FileService:RetryWindowMargin` | 10, 60, 60, `01:00:00` | tiempos límite y margen de la ventana de reintentos para validar el vencimiento |
| `FileService:MaxUploadMB` | 10 | tamaño máximo por archivo base64 (entre 1 y 25); File Service puede tener un límite menor o mayor |
| `Health:SmtpCacheSeconds`, `Health:SmtpTimeoutSeconds` | 30, 10 | caché de la prueba SMTP de `/health/ready` y su tiempo límite |
| `Health:FileServiceCacheSeconds` | 30 | caché del check `fileservice` de `/health/ready` |
| `Health:QueueMaxAgeSeconds` | 900 | antigüedad máxima del correo pendiente más viejo antes de marcar `queue` Unhealthy |
| `Health:QueueStatsSeconds` | 15 | cada cuánto se refresca la foto de la cola para las métricas |
| `Retention:Enabled` | true | `false` apaga el job de limpieza |
| `Retention:BodyDays` | 30 | cuerpo y adjuntos de los `Sent`, `PartiallySent` y `Cancelled` se borran pasado este plazo (los `Failed` los conservan) |
| `Retention:RecordDays` | 365 | los registros terminados (incluidos `Failed`) se borran pasado este plazo |
| `Retention:RunAtHour`, `Retention:BatchSize` | 2, 500 | hora local de la corrida diaria y tamaño de lote |
| `Layout:DefaultSignature` | `Departamento de Sistemas` | firma cuando el pedido no trae `signature`; vacía = sin firma |
| `Seq:ServerUrl`, `Seq:ApiKey` | `http://seq:5341` | vacío = sin Seq |
| `Logging:File:Path`, `Logging:File:RetainedDays` | `logs/mail-services-.log`, 30 | vacío = sin archivo; ruta relativa a la carpeta de la aplicación |
| `Docs:Path` | vacío | carpeta del sitio de documentación compilado; vacío = `docs-site` junto al ejecutable. Si la carpeta no existe, `/docs` responde 404 y el servicio arranca igual |
| `Monitoring:AllowedNetworks` | `["10.0.6.0/24"]` | IP o CIDR desde donde se permite `/health/ready` y `/metrics` (el loopback siempre); el resto recibe `404`. Vacía = sin restricción solo en Development; en otro ambiente, vacía = solo loopback (con un Warning al arrancar). Con balanceador, configurar `ReverseProxy:KnownProxies`/`KnownNetworks`, porque `RemoteIpAddress` sería la del balanceador |
| Prefijo `dpapi:` | `dpapi:<base64>` | cualquier valor de configuración con este prefijo se descifra al arrancar (DPAPI `LocalMachine`, entropía `csd-mail`, nombre anterior del servicio, que se conserva para no invalidar los secretos ya cifrados); se genera con `deploy/protect-secret.ps1` en el mismo servidor. Un valor inválido corta el arranque nombrando la clave |
| `Kestrel:Endpoints:Http` | `Url` `http://*:5080` | Solo como servicio de Windows ([despliegue](despliegue.md), anexo A). En IIS no se configura: el puerto lo da el enlace del sitio, y el resto de la configuración va en variables de entorno del pool. Solo red interna, sin TLS |
| `Scalar:ApiKey` | | solo Development, en user-secrets (`dotnet user-secrets set Scalar:ApiKey "<key>" --project Mail.Api`); nunca en `appsettings*.json` |

### Alta de una API key

La key es un texto ASCII aleatorio, por ejemplo 32 bytes en base64url, generado con PowerShell:
`[Convert]::ToBase64String([Security.Cryptography.RandomNumberGenerator]::GetBytes(32)).TrimEnd('=').Replace('+','-').Replace('/','_')`

Se entrega una sola vez y en la base se guarda solo el hash:

```sql
INSERT INTO mail.ApiClient (SourceApp, Description, KeyHash, CanSend, CanAdmin)
VALUES (N'tareas-programadas', N'Jobs de Hangfire', HASHBYTES('SHA2_256', '<key>'), 1, 0);
```

Key de prueba para desarrollo (`Test_DataInsight`; no se crea en Producción):

```sql
INSERT INTO mail.ApiClient (SourceApp, Description, KeyHash, CanSend, CanAdmin)
VALUES (N'dev-local', N'Pruebas locales con Scalar', HASHBYTES('SHA2_256', '<key>'), 1, 1);
```

La misma key se guarda en user-secrets como `Scalar:ApiKey`. El literal va **sin `N`** (`varchar`): así
`HASHBYTES` hashea los mismos bytes que el UTF-8 de C#; con `N'…'` hashearía UTF-16 y la key no
coincidiría. Rotación: dos filas con la misma `SourceApp` y distinto `KeyHash`. Una key desactivada
deja de funcionar en hasta 60 s (caché; nunca después de su `ExpiresAt`).

Cuando el modo prueba está activo, el correo guarda los destinatarios originales y el estado lo
indica (`testMode.active = true`), para que nunca haya dudas de si un correo "enviado" llegó al
cliente real.

## 8. Observabilidad

Métricas en `GET /metrics` (formato Prometheus, `System.Diagnostics.Metrics` + exporter
OpenTelemetry). Prometheus las raspa; Grafana las grafica.

| Métrica | Etiquetas |
|---|---|
| `mail_enqueued_total` | sourceApp |
| `mail_sent_total` | sourceApp |
| `mail_failed_total` | sourceApp, errorCode |
| `mail_queue_pending` | priority |
| `mail_queue_oldest_seconds` | |
| `mail_send_duration_ms` (p95) | |

En Prometheus los counters salen con sufijo `_total`; los instrumentos no llevan unidad para que el exporter no agregue sufijos. `mail_queue_pending` tiene una serie por `priority` (`High`, `Normal`, `Low`) y cuenta los `Queued`. `oldestPendingSeconds` (también `mail_queue_oldest_seconds`) es la antigüedad del `Queued` con `NextAttemptAt` vencido más viejo; un reintento programado a futuro no cuenta como atascado. Los reintentos transitorios no suman a `mail_failed_total`.

Dashboard Grafana: enviados/fallidos por hora y por aplicación, cola pendiente, errores por código. Está en `deploy/grafana/mail-services-dashboard.json` (importable).

Búsquedas útiles en Seq:
- `Service = 'mail-services' and @Level = 'Error'`
- `CorrelationId = '…'` — toda la historia de un envío.
- `EmailId = '…'`

## 9. SLO y alertas

| SLO | Objetivo |
|---|---|
| Disponibilidad de `POST /v1/emails` | 99,5 % mensual en horario hábil |
| Latencia de encolado | p95 < 500 ms |
| Tiempo hasta envío | 99 % de los correos `normal` enviados en < 5 min |

| Alerta | Condición |
|---|---|
| Caído | `/health/ready` falla 2 min |
| Cola atascada | `mail_queue_oldest_seconds` > 900 |
| SMTP fallando | > 10 % `mail_failed_total` en 15 min, o `smtp` Unhealthy en `ready` |

El canal de alertas de `mail-services` **no** puede ser `mail-services` (webhook de Teams o SMTP directo).

## 10. Runbook

### "No llegan los correos"
**Cómo confirmarlo:** `GET /v1/emails?metadata.taskCode=…&from=hoy` — ¿existe el correo?
**Qué hacer:**
1. **No existe** → el consumidor no llegó a pedirlo. Mirar el job en Hangfire / logs del consumidor
   con el `CorrelationId`.
2. **`Queued` hace rato** → mirar `/health/ready`: si `smtp` falla, ver siguiente entrada; si todo
   sano, revisar que el worker esté corriendo (log `Worker started` y métrica `mail_sent_total`).
3. **`Sent`** → el servidor SMTP lo aceptó. Revisar `testMode.active` (¿se redirigió?) y luego
   spam / reglas del destinatario.
4. **`Failed`** → leer `lastError.code` y buscar la entrada de ese código en este runbook.

### `SMTP_AUTH` o `smtp` Unhealthy
1. Probar conexión desde el servidor: `Test-NetConnection <host> -Port <puerto>`.
2. Si conecta: credenciales vencidas o cambiadas → actualizar `Smtp:Password` y reiniciar.
3. Los correos `Failed` por este motivo se reintentan con `POST /v1/emails/{id}/retry` (o
   reintento masivo por filtro, cuando exista).

### Publicar una versión
Por el pipeline `azure-pipelines.yml` o a mano; el procedimiento completo está en [despliegue](despliegue.md) (puntos 2 y 3).

### Volver a la versión anterior
`rollback.ps1` en el servidor; ver [despliegue](despliegue.md) (punto 4).

### `SMTP_TIMEOUT` frecuente
Servidor SMTP lento o saturado. Bajar `Sending:MaxPerMinute`; revisar `mail_send_duration_ms`.

## 11. Deuda conocida

| Fecha | Deuda | Motivo | Salida |
|---|---|---|---|
| 2026-12-15 | Preparado para varias instancias (sin activar): límite de envío global en SQL, retención con candado SQL y `ReverseProxy` | Con un solo nodo todo se comporta igual; el balanceador es infraestructura | Activar siguiendo [despliegue](despliegue.md) §8 |
| 2026-12-15 | `/health/ready` y `/metrics` se restringen por IP (`Monitoring:AllowedNetworks`), no por autenticación | Prometheus no manda API key y la API atiende directo (IIS o Kestrel) | Si se agrega un proxy inverso, configurar `ForwardedHeaders` |
| 2026-12-15 | Solo HTTP interno (puerto `5080`), sin certificado ni TLS | El servicio es interno: nunca se publica ni sale a internet | La API key y el contenido de los correos viajan sin cifrar en la red interna; si cambia el alcance, volver a HTTPS |
| 2026-12-11 | `OpenTelemetry.Exporter.Prometheus.AspNetCore` en versión prerelease (`1.21.0-beta.1`) | No existe versión estable | Cambiar a la estable cuando salga (ADR 0005) |
| 2026-12-14 | El contrato se publica en `/scalar` (Scalar), el estándar dice `/swagger` | .NET 10 trae OpenAPI nativo; Scalar es la interfaz elegida | Desviación menor; actualizar el estándar o aceptarla |
| 2026-12-14 | Búsqueda por `metadata` sin índice (`JSON_VALUE` sobre `nvarchar(max)`) | Acotada por `SourceApp`, rango de fechas (30 días por defecto) e índice `IX_EmailMessage_SourceApp_CreatedAt` | Columna calculada indexada si hace falta |
| 2026-12-14 | Envío "al menos una vez": si el proceso cae después de que el SMTP aceptó y antes de guardar, el correo vuelve a `Queued` como huérfano y se reenvía | El envío SMTP y el guardado en BD no son atómicos | Aceptado; evaluar un identificador de mensaje para que el destinatario deduplique |
| 2026-12-21 | `FileService:BaseUrl` acepta `http` también en Production | File Service es interno y no tiene TLS (mismo criterio que mail-services) | La key y los adjuntos viajan sin cifrar en la red interna; exigir `https` cuando File Service tenga certificado |
| 2026-12-21 | La carpeta de temporales de adjuntos (`%TEMP%\mail-services-fs`) solo restringe permisos en Windows | El servicio corre solo en Windows | Si se despliega en Linux, crear la carpeta con modo `700` y los archivos con `600` |
| 2026-12-21 | `FileServiceBatchCache` vive en `Sending/` aunque usa `Storage/` y `Observability/` | Solo la usa el envío | Moverla a `Storage/` si otro módulo la necesita |
| 2026-12-14 | La firma se codifica como HTML (`MailConfig` la insertaba sin codificar) | Seguridad | Aceptado |
| 2026-12-15 | Sin paquete NuGet cliente: el estándar §6 pide uno con timeout, reintentos y circuit breaker | El consumidor solo manda el correo y le basta con que el servicio lo reciba; no reintenta ni espera el SMTP (ADR 0005, decisión 5) | Excepción solo para `mail-services`; el estándar no cambia. `csd-reports` decide cuando se construya |
| 2026-12-11 | Datos en el esquema `mail` de la base DataInsight, no en base propia (desviación de ADR 0001) | El equipo no quiere administrar otra base | Mover a base propia si la carga o la disponibilidad de DataInsight afectan al correo (ADR 0005) |

## 12. Historial de cambios

| Versión | Fecha | Cambio | ¿Rompe? |
|---|---|---|---|
| 1.3.0 | 2026-12-22 | Los adjuntos base64 se suben a File Service (`FileService:MaxUploadMB`, `FileService:UploadTimeoutSeconds`); mail-services deja de guardar archivos: se eliminan `Attachments:Path`, `Retention:OrphanMinAgeHours` y el check `storage`; script `database/mail/007` | No (el JSON de `/v1/emails` no cambia) |
| 1.2.0 | 2026-12-21 | Adjuntos por `fileId` de File Service (`/access` al aceptar, descarga y sha256 al enviar); se eliminan `renderId` y `multipart/form-data`; códigos `ATTACHMENT_NOT_FOUND`, `ATTACHMENT_FORBIDDEN`, `ATTACHMENT_EXPIRED`, `EMAIL_ATTACHMENT_EXPIRES_TOO_SOON`, `FILE_SERVICE_UNAVAILABLE`, `ATTACHMENT_CORRUPT`; check `fileservice`; script `database/mail/006` | Sí (`renderId`, `multipart`) |
| 1.1.0 | 2026-12-15 | Documentación técnica publicada en `/docs/` (`docs-site`, `Docs:Path`) | No |
| 1.1.0 | 2026-12-15 | Preparado para varias instancias: `Sending:MaxPerMinute` global (contado en SQL), check `storage` en `/health/ready`, candado de retención, `ReverseProxy:KnownProxies`/`KnownNetworks`; índice `IX_EmailAttempt_StartedAt` (script `database/mail/005`) | No |
| 1.0.0 | 2026-12-15 | Despliegue: secretos `dpapi:`, `Monitoring:AllowedNetworks`, pipeline, scripts y dashboard (`deploy/`, [despliegue](despliegue.md)) | No |
| 0.1.0 | 2026-12-15 | Guía de integración para consumidores (§3.1); no hay paquete cliente | No |
| 0.1.0 | 2026-12-14 | `/health/ready` y `/metrics`; job diario de retención; `POST /v1/emails/{id}/retry` responde 409 `EMAIL_PURGED` si el contenido ya se borró | No |
