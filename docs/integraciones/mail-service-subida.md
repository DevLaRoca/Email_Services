---
title: Subida de adjuntos desde mail-service a File Service
description: Contrato de POST /v1/files para ES-20 (adjuntos base64), según respuesta de File Service del 2026-12-21.
---

Fuente: respuesta de la sesión de File Service (2026-12-21). Complementa [mail-service.md](./mail-service.md).

## Pedido

`POST {BaseUrl}/v1/files`, `multipart/form-data`, un archivo por pedido, partes **en este orden**:
1. `metadata`: JSON (`Content-Type: application/json`, ≤ 64 KB).
2. `file`: contenido.

`file` antes que `metadata` → `400 METADATA_MUST_PRECEDE_FILE`.

```json
{ "fileName": "EstadoCuenta.pdf", "contentType": "application/pdf",
  "retention": "standard", "tags": { "source": "mail-service", "emailId": "…" },
  "correlationId": "<X-Correlation-Id del correo>", "expectedSha256": "<hex, opcional>" }
```

- camelCase. Un campo desconocido devuelve `400 VALIDATION_FAILED`.
- `contentType` es obligatorio, en `metadata` o en la parte `file`.
  - Permitidos: pdf, png, jpeg, gif, webp, tiff, txt, csv, xlsx, xls, docx, doc, rtf, zip, xml y json.
  - `application/octet-stream` y `text/html` → `415 FILE_TYPE_NOT_ALLOWED`.
  - Se comparan los primeros bytes con el tipo declarado; si no coinciden → `415 FILE_TYPE_MISMATCH`.
- Retención: exactamente una de `"retention": "standard"` (30 días) o `expiresAt` (UTC, entre 1 h y 3650 días). Ninguna o las dos → `400 RETENTION_INVALID`.
- `expectedSha256`: si no coincide con el contenido → `422 FILE_CHECKSUM_MISMATCH`.

Encabezados: `X-Api-Key`, `X-Correlation-Id` (opcional) e `Idempotency-Key` (obligatoria).
- Patrón de `Idempotency-Key`: `^[A-Za-z0-9._:-]{1,128}$`.
- Cada app dueña tiene sus propias claves. Una clave vale 24 h o hasta que se purgue el archivo, lo que ocurra después.

| Repetición | Respuesta |
|---|---|
| Misma clave, misma metadata y mismo contenido | `200` con el mismo cuerpo y `fileId` |
| Misma clave, metadata o contenido distinto | `409 IDEMPOTENCY_CONFLICT` |
| Misma clave con la primera subida en curso | `409 IDEMPOTENCY_IN_PROGRESS` |

## Respuesta

`201 Created` (o `200` en una repetición idempotente), con `Location: /v1/files/{fileId}`:

```json
{ "fileId": "…", "fileName": "EstadoCuenta.pdf", "contentType": "application/pdf",
  "size": 84211, "sha256": "<hex minúsculas>", "ownerApp": "mail-service",
  "retention": "standard", "expiresAt": "2027-01-20T18:00:00Z", "createdAt": "…",
  "tags": {…}, "grants": [], "correlationId": "…" }
```

El dueño sale de la API key: `ownerApp = mail-service`, así que mail-service lee el archivo sin grant.
`/access?app=mail-service` devuelve `via: owner` y `caller.expiresAt: null`.

## Errores

| Estado | `code` | Trato en mail-service |
|---|---|---|
| 400 | `VALIDATION_FAILED`, `IDEMPOTENCY_KEY_REQUIRED`, `METADATA_MUST_PRECEDE_FILE`, `RETENTION_INVALID`, `FILE_EMPTY` | definitivo |
| 401 | `AUTH_MISSING`, `AUTH_INVALID` | configuración |
| 403 | `AUTH_SCOPE_MISSING` (falta `files:write`), `RETENTION_FORBIDDEN` | configuración |
| 409 | `IDEMPOTENCY_CONFLICT`, `IDEMPOTENCY_IN_PROGRESS` | definitivo / reintentar |
| 413 | `FILE_TOO_LARGE` | `EMAIL_ATTACHMENT_TOO_LARGE` |
| 415 | `FILE_TYPE_NOT_ALLOWED`, `FILE_TYPE_MISMATCH` | `EMAIL_ATTACHMENT_INVALID` |
| 422 | `FILE_CHECKSUM_MISMATCH`, `FILE_INFECTED` | definitivo |
| 429 | `TOO_MANY_UPLOADS` (> 10 simultáneas por app) | transitorio, respetar `Retry-After` |
| 503 | `FILE_SCAN_UNAVAILABLE`, `STORAGE_UNAVAILABLE` | transitorio |

429, 503 y 5xx se reintentan con la misma `Idempotency-Key`. El resto de los 4xx son definitivos.

## Límites

- **10 MB por archivo** por defecto. Un administrador puede subirlo para `mail-service` hasta 25 MB.
- `Limits:MaxAttachmentMB` (15 MB por correo) no debe aceptar un archivo más grande que el límite por archivo.

## Key

No se agrega `files:write` a la key actual. Se crea una **key nueva** con `files:read`, `files:write` y `files:check-access`,
y la anterior se revoca cuando ya no se use. Pasos en FS-42 paso 7 (developeractions de File Service).

Prueba (`$km2` = key nueva):

```powershell
'{"fileName":"prueba.pdf","contentType":"application/pdf","retention":"standard"}' | Set-Content -Encoding ascii mail-subida.json
curl.exe -s -o NUL -w "%{http_code}" -X POST "$u/v1/files" -H "X-Api-Key: $km2" -H "Idempotency-Key: prueba-es20-1" -F "metadata=<mail-subida.json;type=application/json" -F "file=@prueba.pdf;type=application/pdf"
```

Esperado: `201`. Si se repite el mismo comando: `200`.

## Impacto en ES-20 (notas para el spec)

- `DefaultContentType` hoy devuelve `application/octet-stream` para todo lo que no es `.pdf`, y File Service lo rechaza.
  Hay que inferir el tipo por extensión (lista permitida); un tipo no permitido se rechaza al aceptar con `EMAIL_ATTACHMENT_INVALID`.
- Límite por archivo configurable (`FileService:MaxUploadMB`, 10 por defecto), validado antes de subir → `EMAIL_ATTACHMENT_TOO_LARGE`.
- Enviar `expectedSha256` calculado localmente. Así sobra la comparación posterior a la respuesta.
- La `Idempotency-Key` hex SHA-256 (64 caracteres) cumple el patrón.
- El reintento del consumidor después de 24 h con la misma key de correo ya lo resuelve la búsqueda por idempotencia de mail-services.
- `FILE_INFECTED` → definitivo: `400 EMAIL_ATTACHMENT_INVALID` (o un código propio; decidir en el spec).
- La key nueva reemplaza a la de ES-19 en `FileService:ApiKey`; ES-19 puede usarla desde el inicio. Cada app admite 2 keys vigentes, así que no hay corte: la anterior se revoca cuando mail-services ya use la nueva.
- `429 TOO_MANY_UPLOADS` llega con `Retry-After: 5`. Es el único 429 de File Service: no hay rate limit por minuto, y `/access` y la descarga nunca responden 429.
- **ADR nuevo de mail-services** (lo recomienda File Service): base64 se sube a File Service y mail-services no guarda archivos, lo que reemplaza la parte de ADR 0006 sobre base64 pequeño en mail-services.
- Traducción de errores de subida a códigos de mail-services: sección 4b de la guía actualizada de File Service (su repo).
- Red: el firewall de ADFS-SERVER en el puerto 5090 solo acepta su subred y las IP de la regla. Si el servidor de mail-services está en otra subred, hay que agregar su IP.
