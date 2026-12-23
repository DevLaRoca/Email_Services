# 0006 — Los adjuntos de csd-mail pasan a ser referencias a csd-docs

Reemplazada en parte por ADR 0007 (base64).

- **Estado:** Aceptado (2026-12-21). La parte "base64 pequeño guardado en csd-mail" la reemplaza un ADR nuevo en ES-20; fuera de alcance: cortacircuitos
- **Fecha:** 2026-12-15
- **Decide:** _pendiente_ (coordinado con csd-reports y csd-docs)

## Contexto

Se decidió crear un tercer servicio compartido, **csd-docs** (nombre tentativo), además de csd-reports y
csd-mail. Su alcance es solo guardar, entregar y retener archivos. Lo usarán los tres servicios y otras
aplicaciones ya publicadas.

Hoy los archivos se guardan directo en una carpeta compartida de red (`ConfigServices/Config/FileConfig.cs`:
`\\<servidor>\<Test|"">\<carpeta>`), sin metadatos, sin permisos por aplicación, sin retención y con la ruta
en el código. csd-reports correrá en varias instancias y necesita almacenamiento compartido.

En csd-mail, los adjuntos se reciben hoy de tres formas: base64 en el JSON, `multipart/form-data` y `renderId`
(csd-reports, hoy un stub `IReportFileSource`). Los dos primeros se guardan en disco con `IAttachmentStore`
(`Attachments:Path`, carpeta compartida con varias instancias desde ES-18) y se purgan a los 30 días.

Contrato tentativo de csd-docs v1 (se cierra en su propio diseño):

| Endpoint | Qué hace |
|---|---|
| `POST /v1/files` | sube (stream/multipart) con `Idempotency-Key` → `{ fileId }`. Metadatos: nombre, contentType, tamaño, sha256, sourceApp, retención (`expiresAt` o clase temporal 24 h / estándar / permanente), etiquetas, correlationId |
| `GET /v1/files/{id}` | descarga en stream (soporta `Range`) |
| `GET /v1/files/{id}/meta` | solo metadatos |
| `POST /v1/files/{id}/grants` | da lectura a otra aplicación |
| `POST /v1/files/{id}/links` | enlace de descarga temporal firmado |
| `DELETE /v1/files/{id}` | baja lógica; la retención purga |

## Decisión

csd-mail deja de recibir archivos grandes: los adjuntos se pasan como **referencias**
`attachments: [{ fileId, fileName?, inline?, contentId? }]` a csd-docs. csd-mail valida la referencia al
aceptar el correo, guarda solo la referencia en la outbox y descarga el archivo al enviarlo. Se mantiene base64
**solo para adjuntos pequeños** (tope configurable, ~1–2 MB por correo) para consumidores `net48` simples.
`renderId` y `multipart/form-data` se eliminan.

## Requisitos de csd-mail para el contrato de csd-docs

Lo que csd-docs debe ofrecer para que csd-mail pueda integrarse sin huecos:

1. **Dueño y permisos en `/meta`.** `GET /meta` devuelve `ownerApp` y si una app dada puede leer el archivo
   (o un endpoint `GET /v1/files/{id}/access?app=X`). csd-mail debe comprobar que **el `sourceApp` que envía el
   correo** es dueño del archivo o tiene grant; no basta con que csd-mail pueda leerlo. Sin esto, la app A podría
   adjuntar archivos de la app B conociendo su `fileId` (diputado confundido).
2. **`size`, `sha256`, `contentType` y `expiresAt` en `/meta`**, para validar tamaño y vencimiento al aceptar sin
   descargar, y comprobar integridad al descargar.
3. **Códigos de error estables** en problem+json: `FILE_NOT_FOUND` (404), `FILE_FORBIDDEN` (403),
   `FILE_EXPIRED` / borrado lógico (410). csd-mail los traduce a sus propios códigos (ver abajo).
4. **Retención por defecto para archivos que se adjuntan a correo: clase estándar, ≥ 30 días.** csd-mail
   reintenta y permite `POST /v1/emails/{id}/retry` mientras conserva el cuerpo (`Retention:BodyDays` = 30).
   Opcional en v2: `POST /v1/files/{id}/holds` para que csd-mail retenga el archivo mientras el correo siga vivo.
5. **Propagación de correlación:** csd-docs acepta y registra `X-Correlation-Id` (y `traceparent` si se adopta
   OpenTelemetry).
6. **Credencial de csd-mail como cliente** de csd-docs (client credentials), con lectura por grant.

## Comportamiento de csd-mail (issue de integración, csd-mail 1.2)

- **Al aceptar (`POST /v1/emails` → 202):** por cada `fileId`, `GET /meta`; validar existencia, permiso del
  `sourceApp`, tamaño total (`Limits:MaxAttachmentMB`) y vencimiento. Error → `400` con `ATTACHMENT_NOT_FOUND`,
  `ATTACHMENT_FORBIDDEN`, `ATTACHMENT_EXPIRED`, `EMAIL_ATTACHMENT_TOO_LARGE` o `EMAIL_ATTACHMENT_EXPIRES_TOO_SOON`
  (si `expiresAt` cae antes de `scheduledAt` + ventana de reintentos). Si csd-docs no responde: `503` con
  `Retry-After` (el consumidor reintenta; no se acepta un correo con adjuntos sin validar).
- **Al enviar (worker):** descarga en stream; archivos grandes a temporal, no a memoria; un mismo `fileId` se
  descarga una vez por lote. Se comprueba el `sha256`.
  - csd-docs caído / timeout → transitorio (`ATTACHMENT_UNAVAILABLE`), reintento según la política de la outbox.
  - 404 / 410 / 403 / sha256 distinto → definitivo, con `ATTACHMENT_NOT_FOUND`, `ATTACHMENT_EXPIRED`,
    `ATTACHMENT_FORBIDDEN` o `ATTACHMENT_CORRUPT` en `lastError.code`.
- Llamadas a csd-docs con timeout y cortacircuitos. csd-docs **no** entra en `/health/ready` como fallo (la API
  sigue encolando, mismo criterio que SMTP); a lo sumo `Degraded`.
- Imágenes en el cuerpo: `{ fileId, inline: true, contentId }`.
- Métricas: `mail_attachment_fetch_seconds`, `mail_attachment_fetch_errors_total{code}`.
- csd-mail no guarda archivos referenciados ni borra nada en csd-docs.

## Qué se elimina o cambia en csd-mail

| Hoy | Después |
|---|---|
| `renderId` + `IReportFileSource` (stub) + `Reports:StubPath` | se elimina (sin consumidores aún; no rompe a nadie) |
| `multipart/form-data` | se elimina (lo grande va por `fileId`) |
| base64 con tope `MaxAttachmentMB` | base64 solo para pequeños (`Limits:MaxInlineAttachmentKB`) |
| `IAttachmentStore` en `Attachments:Path` + check `storage` + purga a 30 días | solo para el base64 pequeño (o en BD); se revisa si la carpeta compartida sigue haciendo falta |

## Coordinación entre los tres servicios

- **Autenticación — decidido (2026-12-15, usuario): API key por aplicación en los tres servicios, sin JWT.** csd-mail ya usa
  `X-Api-Key` por aplicación (hash SHA-256, permisos `send`/`admin`, vencimiento y baja). Los tres servicios son
  internos y van por HTTP sin TLS, así que un JWT viaja igual de expuesto que una key y su ventaja (vida corta) es
  marginal; en cambio exige un emisor que hoy no existe (otro servicio que operar, llaves de firma que rotar,
  caché de tokens en cada consumidor `net48`). csd-reports aún no empieza: se alinea al mismo esquema y desaparece
  la decisión del emisor común. Llamadas entre servicios: cada servicio tiene su propia key en el otro (csd-mail
  tiene una key en csd-docs). Se migra a JWT solo si aparece un proveedor de identidad corporativo (Entra ID /
  AD FS) o un servicio se expone fuera de la red interna.
- **Observabilidad.** csd-mail usa Serilog + Seq y Prometheus (`/metrics`), no OpenTelemetry. Alinear el estándar
  o dejar escrito que conviven.
- Nombres definitivos (csd-reports, csd-mail, csd-docs) y repositorio de csd-docs.

## Respuesta de csd-reports (2026-12-15)

csd-reports aceptó los requisitos 1–6. Queda acordado:

- **Autenticación:** csd-reports también usa API key por aplicación (`X-Api-Key`, hash SHA-256, permisos,
  vencimiento, rotación con 2 keys vigentes; csd-mail ya la soporta con dos filas por `SourceApp`). JWT solo para
  usuarios del visor de reportes. Cada servicio tiene su propia key en csd-docs.
- **Dueño y grants:** csd-reports sube el reporte como dueño (`ownerApp = csd-reports`) y en el mismo paso da
  lectura al `sourceApp` que lo pidió. csd-mail valida dueño o grant de ese `sourceApp`.
- **Identificador de aplicación común:** para que el grant funcione, el nombre de la aplicación debe ser el
  **mismo** en los tres servicios (`SourceApp` de `mail.ApiClient` = aplicación en csd-reports = aplicación en
  csd-docs). Definir una sola lista de nombres (ej. `tareas-programadas`, `crm`, `portal-clientes`).
- **Retención:** el render acepta `temporary` (24 h, por defecto) o `standard` (≥ 30 días). El consumidor que
  adjunta el reporte a un correo pide `standard`; si manda un `temporary`, csd-mail lo rechaza con
  `EMAIL_ATTACHMENT_EXPIRES_TOO_SOON`. `holds` queda para v2.
- **Flujo:**
  ```
  consumidor → POST csd-reports /v1/renders (retention: standard) ← Completed con fileId
  consumidor → POST csd-mail /v1/emails  attachments: [{ fileId, fileName }]
  csd-mail   → GET csd-docs /v1/files/{id}/meta  (dueño/grant del sourceApp, tamaño, vencimiento)
  worker     → GET csd-docs /v1/files/{id}       (verifica sha256) → envía
  ```
  El `renderId` nunca llega a csd-mail.
- **Correlación:** el consumidor manda el mismo `X-Correlation-Id` a csd-reports y a csd-mail; cada servicio lo
  propaga a csd-docs.
- **Lo que csd-docs v1 agrega por csd-reports:** subida por streaming con `Idempotency-Key`, grants al subir,
  clase `temporary`, enlaces firmados (`/links`) para el visor.

**Pendientes:**
- **Observabilidad (decide el líder del proyecto):** csd-reports usa Prometheus + Loki + Tempo vía OpenTelemetry
  y propone que csd-mail mande sus logs a Loki en lugar de Seq. Para csd-mail el cambio es chico (sink
  `Serilog.Sinks.Grafana.Loki`, activado por configuración; vacío = apagado, como Seq). Las métricas `/metrics` ya
  son compatibles. Trazas (Tempo) en csd-mail serían un cambio aparte.
- **Quién construye csd-docs y en qué repositorio.** Bloquea la Fase 3 de csd-reports y los adjuntos de csd-mail
  (1.2). No bloquea la primera publicación de csd-mail (1.1).
- Guía de integración de csd-mail (§3.1) en 1.2: pedir `retention: standard` al renderizar y reusar el mismo
  `X-Correlation-Id`.

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| Seguir con carpeta compartida por servicio | sin metadatos, permisos ni retención; cada servicio repite lo mismo |
| csd-mail guarda copia del archivo al aceptar | duplica almacenamiento y retención; csd-docs ya retiene |
| Validar solo que csd-mail pueda leer el archivo | permite adjuntar archivos de otra aplicación |
| Esperar csd-docs para la primera publicación de csd-mail | bloquea csd-mail por un servicio que aún no existe |

## Consecuencias

**Mejora:** un solo mecanismo de adjuntos para reportes, facturas y archivos subidos; csd-mail deja de
almacenar archivos; permisos y retención centralizados.

**Empeora o cuesta:** csd-mail depende de csd-docs para aceptar y enviar correos con adjuntos; latencia extra
al aceptar (`/meta`); retrabajo de ES-5/ES-6/ES-18 en adjuntos.

**Hay que vigilar:** archivos que vencen antes del envío o del reenvío; consumidores que dan grant a csd-mail
pero no al `sourceApp` correcto; tamaño de lotes con el mismo adjunto.

**Orden:** la primera publicación de csd-mail (1.1, ES-9 + ES-18) sale como está. La integración con csd-docs es
un issue aparte (csd-mail 1.2, cambio aditivo en v1 salvo la baja de `renderId`/multipart, que no tienen
consumidores) que depende del contrato v1 de csd-docs.
