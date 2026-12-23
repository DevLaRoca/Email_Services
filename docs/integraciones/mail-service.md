---
title: Integración de mail-service con File Service
description: Guía para el repo de mail-service — validar adjuntos con /access y descargarlos con verificación de sha256.
---

Esta guía se aplica en el repo de `mail-service` (`Email_Services`). File Service solo agregó a `/v1` el campo
`caller` en la respuesta de `/access` (cambio aditivo).
Contrato de referencia: [API v1](/plan/api/) y [consumidores](/plan/consumidores/#mail-service).

## 1. Cambios en mail-service

| Hoy | Cambio |
|---|---|
| `EmailAttachmentRequest(FileName, ContentType, ContentBase64, RenderId, Inline, ContentId)` | agregar `FileId` (Guid); una sola fuente por adjunto (`fileId` o `contentBase64`); quitar `renderId` y `multipart` (ADR 0006) |
| `AttachmentStorageKind { Disk, Report }`, `StorageRef` | nuevo valor `FileService` con `StorageRef` = `fileId`; columnas nuevas `Sha256` y `ExpiresAt` en `EmailAttachment` (migración EF, base propia) |
| `IReportFileSource` usado por `MimeMessageFactory` | reemplazar por `IFileServiceClient` con `CheckAccessAsync` y `OpenReadAsync` |
| Un solo código `ATTACHMENT_UNAVAILABLE` | definitivos: `ATTACHMENT_NOT_FOUND`, `ATTACHMENT_EXPIRED`, `ATTACHMENT_FORBIDDEN`, `ATTACHMENT_CORRUPT`; transitorio: `ATTACHMENT_UNAVAILABLE` (`SendCodes` + `SmtpErrorClassifier`) |
| `EmailCodes` sin códigos de referencia | agregar `ATTACHMENT_NOT_FOUND`, `ATTACHMENT_FORBIDDEN`, `ATTACHMENT_EXPIRED` y `EMAIL_ATTACHMENT_EXPIRES_TOO_SOON` (400) |
| `SourceApp` libre (100 caracteres) | File Service exige `^[a-z0-9-]{3,40}$`; si el `sourceApp` no cumple, `ATTACHMENT_FORBIDDEN` sin llamar |

## 2. Configuración

| Clave | Valor |
|---|---|
| `FileService:BaseUrl` | URL base configurable (pruebas: `http://ADFS-SERVER:5090`; nunca constante en el código) |
| `FileService:ApiKey` | `dpapi:…` (mismo mecanismo `DpapiSecrets`); en servidor, por variable de entorno `FileService__ApiKey` |
| `FileService:AccessTimeoutSeconds` | timeout de `/access` (sugerido 10) |
| `FileService:DownloadTimeoutSeconds` | timeout de la descarga (sugerido 60) |
| `FileService:RetryWindowMargin` | margen sobre la ventana de reintentos (sugerido 1 h) |

La key pertenece a la app `mail-service` con scopes `files:read`, `files:check-access` y `files:write` (este último
solo para subir los adjuntos base64, sección 4b). Los scopes son de cada key: cambiarlos exige key nueva
(`developeractions/FS-42`, paso 7). No se escribe en el repo.

Todas las llamadas llevan `X-Api-Key` y `X-Correlation-Id` (el del correo). File Service lo devuelve y lo registra.

## 3. Al aceptar el correo (`POST /v1/emails`)

Por cada adjunto con `fileId`, sin descargar:

```http
GET {BaseUrl}/v1/files/{fileId}/access?app={sourceApp}
X-Api-Key: <key de mail-service>
X-Correlation-Id: <id del correo>
```

```json
{ "fileId": "…", "app": "tareas-programadas", "allowed": true, "via": "grant", "status": "available",
  "fileName": "…", "contentType": "application/pdf", "size": 84211, "sha256": "…",
  "expiresAt": "2027-01-20T12:00:05Z",
  "caller": { "app": "mail-service", "via": "grant", "expiresAt": "2026-12-28T12:00:00Z" } }
```

`expiresAt: null` = el archivo no vence. `caller.expiresAt: null` = el grant no vence (o `mail-service` es dueño).
`status` solo toma tres valores: `available`, `expired` o `deleted`. Un archivo que se está subiendo o que fue
rechazado (antivirus, subida fallida) responde siempre `404 FILE_NOT_FOUND`, nunca un `200` con otro estado.
Con `status: available`, `size` (bytes, > 0) y `sha256` (64 caracteres hex en minúsculas) siempre traen valor.

**Ventana de reintentos** = suma de `RetryPolicy.Delays` (1 m, 5 m, 30 m, 2 h, 6 h ≈ 8 h 36 m) + `RetryWindowMargin`.
Límite = `ahora + ventana` (hoy `mail-service` no tiene envío programado; si se agrega, contar desde la fecha programada).
Un archivo `temporary` (24 h) pasa esta validación; lo que lo limita es el reenvío manual, que fallará cuando venza.

| Respuesta | Respuesta de mail-service (`400`) |
|---|---|
| `200`, `allowed: true`, `status: available`, vencimientos posteriores al límite | acepta; guarda `size`, `sha256`, `contentType` y `ExpiresAt` = el menor entre `expiresAt` y `caller.expiresAt` |
| `200`, `allowed: false` (sin acceso, app inexistente o inactiva) | `ATTACHMENT_FORBIDDEN` |
| `200`, `status: expired` o `deleted` | `ATTACHMENT_EXPIRED` |
| `200`, `allowed: true`, `expiresAt` o `caller.expiresAt` antes del límite | `EMAIL_ATTACHMENT_EXPIRES_TOO_SOON` |
| `403 FILE_FORBIDDEN` | `ATTACHMENT_FORBIDDEN`: el productor no dio grant a `mail-service` |
| `403 AUTH_SCOPE_MISSING` | error de configuración de `mail-service` (falta `files:check-access`): `503` y alerta; no culpar al consumidor |
| `404 FILE_NOT_FOUND` | `ATTACHMENT_NOT_FOUND` (inexistente, subiendo o rechazado) |
| `400 VALIDATION_FAILED` (`app` inválida) | `ATTACHMENT_FORBIDDEN` (no debería llegar: se valida el patrón antes) |
| `401` | error de configuración (key): `503` y alerta |
| File Service caído, `5xx` o timeout | `503` con `Retry-After`; no se aceptan correos con adjuntos sin validar |

Siempre distinguir los `403` por `code`, no solo por el estado.

### Grant del productor

El productor da el grant a `mail-service` **con 7 días de vencimiento** (`expiresAt` = subida + 7 d):

```http
POST {BaseUrl}/v1/files/{fileId}/grants
{ "app": "mail-service", "expiresAt": "2026-12-28T12:00:00Z" }
```

Cubre el envío y sus reintentos. Si el correo no sale en una semana el permiso cae solo. `mail-service` no revoca
nada. **Soporte:** un reenvío manual (`POST /v1/emails/{id}/retry`) después de que venció el grant falla con
`ATTACHMENT_FORBIDDEN`; es lo esperado. Hay que pedir al productor un grant nuevo.

## 4. Al enviar (worker)

```http
GET {BaseUrl}/v1/files/{fileId}
X-Api-Key: <key de mail-service>
X-Correlation-Id: <id del correo>
```

1. Leer el stream a un archivo temporal (no a memoria) calculando `SHA-256` al vuelo.
2. Comparar con el `sha256` guardado al aceptar. Solo como referencia: el `ETag` es el mismo hash en hex minúsculas
   **entre comillas** (`ETag: "9f2c…"`, ETag fuerte de HTTP) y `Repr-Digest: sha-256=:<base64>:` es el mismo hash en base64.
3. Si difiere: **no enviar**, marcar fallo definitivo `ATTACHMENT_CORRUPT`, borrar el temporal.
4. Un mismo `fileId` se descarga una vez por lote. Borrar el temporal al terminar.

| Respuesta | Clasificación |
|---|---|
| `200` con hash igual | envía |
| `200` con hash distinto | definitivo: `ATTACHMENT_CORRUPT` |
| `5xx`, `503 STORAGE_UNAVAILABLE`, timeout, error de red | transitorio: `ATTACHMENT_UNAVAILABLE`, reintento según `RetryPolicy` |
| `410 FILE_EXPIRED` | definitivo: `ATTACHMENT_EXPIRED` |
| `404 FILE_NOT_FOUND` | definitivo: `ATTACHMENT_NOT_FOUND` |
| `403 FILE_FORBIDDEN` | definitivo: `ATTACHMENT_FORBIDDEN` (grant vencido o revocado) |
| `403 AUTH_SCOPE_MISSING`, `401` | transitorio con alerta (configuración) |

## 4b. Adjuntos base64: subirlos a File Service

`mail-service` sube a File Service los adjuntos que recibe en base64 y queda como **dueño** (`ownerApp` sale de la
API key): los descarga en el worker sin grant y `/access?app=mail-service` responde `via: owner`.

```http
POST {BaseUrl}/v1/files
X-Api-Key: <key de mail-service>
Idempotency-Key: mail:{emailId}:{indice}
X-Correlation-Id: <id del correo>
Content-Type: multipart/form-data; boundary=…
```

Dos partes, en este orden: `metadata` (JSON, `application/json`, máx. 64 KB) y `file` (el contenido). Metadata en
camelCase; un campo desconocido es `400 VALIDATION_FAILED`:

```json
{ "fileName": "EstadoCuenta.pdf", "contentType": "application/pdf", "retention": "standard",
  "tags": { "source": "mail-service", "emailId": "…" }, "correlationId": "…" }
```

- **Retención:** `retention` (`standard` = 30 días) **o** `expiresAt` (UTC, de 1 h a 3650 días), exactamente uno.
- **Tipos:** por defecto pdf, png, jpeg, gif, webp, tiff, txt, csv, xlsx, xls, docx, doc, rtf, zip, xml, json.
  `application/octet-stream` y `text/html` siempre se rechazan. El contenido debe corresponder al tipo declarado.
- **Tamaño:** 10 MB por archivo por defecto (configurable por app hasta 25 MB). `Limits:MaxAttachmentMB` no debe
  admitir archivos mayores que el máximo de la app en File Service.
- **Idempotencia:** `Idempotency-Key` obligatoria (`^[A-Za-z0-9._:-]{1,128}$`), por app dueña, vigente 24 h o hasta la
  purga. Repetir igual → `200` con el mismo `fileId`; con metadata o contenido distinto → `409 IDEMPOTENCY_CONFLICT`;
  mientras la primera sigue → `409 IDEMPOTENCY_IN_PROGRESS`.
- **Respuesta:** `201 Created` (`200` en la repetición) con `fileId`, `size`, `sha256` (hex minúsculas), `ownerApp`,
  `retention` y `expiresAt`.

| Respuesta | Qué hace `mail-service` |
|---|---|
| `201` / `200` | guarda la referencia (`fileId`, `size`, `sha256`, `expiresAt`) |
| `400` (`VALIDATION_FAILED`, `FILE_EMPTY`, `RETENTION_INVALID`, …) | `400 EMAIL_ATTACHMENT_INVALID` |
| `413 FILE_TOO_LARGE` | `400 EMAIL_ATTACHMENT_TOO_LARGE` |
| `415 FILE_TYPE_NOT_ALLOWED` / `FILE_TYPE_MISMATCH` | `400 EMAIL_ATTACHMENT_INVALID` |
| `422 FILE_INFECTED` | `400 EMAIL_ATTACHMENT_INVALID` (no revelar detalle del antivirus) |
| `401`, `403 AUTH_SCOPE_MISSING` | configuración (falta `files:write`): `503` y alerta |
| `429 TOO_MANY_UPLOADS`, `503`, `5xx`, timeout | transitorio: reintentar con la **misma** `Idempotency-Key`, respetando `Retry-After` |

## 5. Health y red

`GET {BaseUrl}/health/ready` es **anónimo** (sin `X-Api-Key`): `200` con `Healthy` o `503` con `Unhealthy`
(almacenamiento, base de datos o esquema). File Service **no** entra como fallo en el `/health/ready` de
`mail-service`; a lo sumo `Degraded` si no responde o da `503`.

La restricción de red es del firewall del servidor, no de la aplicación: el puerto 5090 de `ADFS-SERVER` solo acepta
la misma subred del servidor y las IP agregadas a la regla `file-services 5090`. Si el servidor de `mail-service` está
en otra subred, hay que agregar su IP a esa regla (vale para todo el API, no solo para el health).

## 5b. Límites de peticiones

File Service **no** tiene rate limit por minuto ni cuotas (solo red interna). El único `429` es
`TOO_MANY_UPLOADS`: más de 10 subidas **simultáneas** de la misma app (configurable por app), con `Retry-After: 5`.
`/access` y la descarga nunca responden `429`.

## 6. Pruebas de aceptación

Contra pruebas (`http://ADFS-SERVER:5090`), con la variable `$u` y las keys de `mail-service` (`$km`) y de una app
productora de prueba (`$kp`). Los pasos de preparación están en la acción FS-42 (developeractions).

| Caso | Comando | Esperado |
|---|---|---|
| Con acceso | `curl.exe -s "$u/v1/files/$id/access?app=prueba-productora" -H "X-Api-Key: $km" \| jq -c "[.allowed, .via, .caller.via]"` | `[true,"owner","grant"]` |
| Sin acceso | igual con `app=otra-app-sin-grant` | `[false,null,"grant"]` |
| `app` inválida | `curl.exe -s -o NUL -w "%{http_code}" "$u/v1/files/$id/access?app=X" -H "X-Api-Key: $km"` | `400` |
| Inexistente | `curl.exe -s -o NUL -w "%{http_code}" "$u/v1/files/$(New-Guid)/access?app=prueba-productora" -H "X-Api-Key: $km"` | `404` |
| Sin grant a `mail-service` | `/access` de un archivo sin grant con la key `$km` | `403` con `code = FILE_FORBIDDEN` |
| Descarga e integridad | `curl.exe -s -D - -o bajado.pdf "$u/v1/files/$id" -H "X-Api-Key: $km"` y `certutil -hashfile bajado.pdf SHA256` | `ETag` (sin las comillas) igual al hash calculado |
| Vence pronto | grant a `mail-service` con `expiresAt` = ahora + 1 h | `POST /v1/emails` responde `400 EMAIL_ATTACHMENT_EXPIRES_TOO_SOON` |
| File Service caído | detener el sitio o apuntar `BaseUrl` a un puerto cerrado | `POST /v1/emails` responde `503` con `Retry-After` |
| Hash distinto | test automatizado del worker con un `IFileServiceClient` falso que devuelve otro contenido | el correo queda en fallo `ATTACHMENT_CORRUPT`, no se envía |
| Punta a punta | correo con `fileId` y grant de 7 días | llega al buzón de pruebas con el adjunto íntegro |
