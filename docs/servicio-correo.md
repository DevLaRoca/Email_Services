# `csd-mail` — servicio de correo

Estado: **propuesto**. Cumple el [estándar de servicio](estandar-servicio.md). Decisión de diseño:
[ADR 0002](adr/0002-correo-asincrono-outbox.md).

---

## 1. Qué hace y qué no hace

**Hace:**
- Recibe pedidos de correo por HTTP, los guarda en una cola persistente y responde de inmediato.
- Envía por SMTP en segundo plano, con reintentos ante errores transitorios.
- Guarda el estado y el resultado de cada correo y de cada destinatario.
- Aplica el modo prueba del entorno (redirección, máximo de destinatarios).
- Renderiza plantillas simples (asunto y cuerpo con datos).
- Adjunta archivos subidos o generados por `csd-reports` (por `renderId`).

**No hace:**
- Decidir **a quién** se envía (eso es negocio del consumidor: SP de destinatarios, etc.).
- Generar reportes.
- Marketing masivo (campañas, bajas, tracking de aperturas). Si aparece esa necesidad, se evalúa
  un proveedor externo.

## 2. Consumidores

| Aplicación | Uso | Desde |
|---|---|---|
| `csd-scheduler` / Tareas Programadas | reportes y resúmenes programados | primera migración |
| _agregar al conectar cada módulo_ | | |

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
    { "renderId": "b1c2…", "fileName": "EstadoCuenta.pdf" },
    { "fileName": "nota.txt", "contentType": "text/plain", "contentBase64": "SG9sYQ==" }
  ],
  "priority": "normal",
  "metadata": { "taskCode": "57", "customer": "C00123" }
}
```

- `body` o `template` (uno de los dos). Plantilla: `{ "key": "estado-cuenta", "data": { … } }`.
- `attachments[].renderId` toma el archivo directo de `csd-reports`, sin pasar los bytes por el
  consumidor.
- `metadata` es libre y se puede buscar después (sirve para responder "¿le llegó al cliente X?").

Respuestas:

| Código | Cuándo | Cuerpo |
|---|---|---|
| `202 Accepted` | encolado | `{ "id": "…", "status": "Queued" }` |
| `200 OK` | misma `Idempotency-Key` ya recibida | el correo existente, sin duplicar |
| `400` | validación (`EMAIL_NO_RECIPIENTS`, `EMAIL_ATTACHMENT_TOO_LARGE`, …) | problem+json |
| `401/403` | key inválida | problem+json |
| `503` | cola o BD no disponibles | problem+json — el cliente reintenta |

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

### Otros

| Endpoint | Para |
|---|---|
| `GET /v1/emails?sourceApp=&status=&from=&to=&metadata.taskCode=` | buscar (paginado) |
| `POST /v1/emails/{id}/retry` | reintentar a mano un `Failed` |
| `POST /v1/emails/{id}/cancel` | cancelar uno todavía `Queued` |
| `GET /health/live`, `GET /health/ready` | salud (BD + conexión SMTP + antigüedad de cola) |

## 4. Idempotencia

`Idempotency-Key` es única por `SourceApp`. Formato recomendado para el scheduler:
`{taskCode}:{periodo}:{destinatario}` — por ejemplo `57:2026-W48:C00123`. Así, si el job se
reintenta o se ejecuta dos veces, el cliente C00123 recibe **un** correo esa semana. Esto resuelve
el problema de duplicados documentado en `EVALUACION_ARQUITECTURA.md` §1.3.

## 5. Modelo de datos (base propia `CSD_Mail` o esquema `mail`)

| Tabla | Contenido |
|---|---|
| `EmailMessage` | id, sourceApp, idempotencyKey (único con sourceApp), subject, body, status, priority, createdAt, nextAttemptAt, attempts, sentAt, correlationId, metadata (JSON) |
| `EmailRecipient` | messageId, address, kind (to/cc/bcc), status (Pending/Sent/Invalid/Rejected), smtpStatus |
| `EmailAttachment` | messageId, fileName, contentType, size, storage (ruta o `renderId`) |
| `EmailAttempt` | messageId, startedAt, elapsedMs, result, errorCode, errorMessage |
| `ApiClient` | sourceApp, keyHash, activo, límites |

Retención: cuerpo y adjuntos 30 días; metadatos y estados 1 año.

## 6. Envío y reintentos

- Worker toma lotes de `Queued` con `nextAttemptAt <= ahora` (con bloqueo de fila para poder
  correr más de una instancia sin duplicar).
- Errores **transitorios** (timeout, conexión, 4xx SMTP temporales): reintento a 1 min, 5 min,
  30 min, 2 h, 6 h → después `Failed`.
- Errores **permanentes** (autenticación, dirección rechazada 5xx, adjunto inexistente): `Failed`
  sin reintento.
- Límite de envíos por minuto configurable, para no ser bloqueados por el servidor SMTP.
- Prioridad `high` se procesa antes (alertas operativas).

## 7. Configuración

| Clave | Ejemplo | Nota |
|---|---|---|
| `Smtp:Host`, `Smtp:Port`, `Smtp:User`, `Smtp:Password`, `Smtp:UseTls` | | password protegida, nunca en git |
| `Smtp:TimeoutMs` | 30000 | igual al actual `MailConfig.DefaultTimeoutMs` |
| `Sending:MaxPerMinute` | 120 | |
| `Sending:BatchSize` | 20 | |
| `Limits:MaxAttachmentMB` | 15 | total por correo |
| `TestMode:RedirectTo` | `qa@…` | **vacío en Producción** — reemplaza `Test:RedirectEmailTo` del `App.config` de Tareas |
| `TestMode:MaxRecipients` | 3 | |

Cuando el modo prueba está activo, el correo guarda los destinatarios originales y el estado lo
indica (`testMode.active = true`), para que nunca haya dudas de si un correo "enviado" llegó al
cliente real.

## 8. Observabilidad

Métricas:

| Métrica | Etiquetas |
|---|---|
| `mail_enqueued_total` | sourceApp |
| `mail_sent_total` | sourceApp |
| `mail_failed_total` | sourceApp, errorCode |
| `mail_queue_pending` | priority |
| `mail_queue_oldest_seconds` | |
| `mail_send_duration_ms` (p95) | |

Dashboard Grafana: enviados/fallidos por hora y por aplicación, cola pendiente, errores por código.

Búsquedas útiles en Seq:
- `Service = 'csd-mail' and @Level = 'Error'`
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

El canal de alertas de `csd-mail` **no** puede ser `csd-mail` (webhook de Teams o SMTP directo).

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

### `SMTP_TIMEOUT` frecuente
Servidor SMTP lento o saturado. Bajar `Sending:MaxPerMinute`; revisar `mail_send_duration_ms`.

## 11. Deuda conocida

_(vacío)_

## 12. Historial de cambios

| Versión | Fecha | Cambio | ¿Rompe? |
|---|---|---|---|
| — | — | — | — |
