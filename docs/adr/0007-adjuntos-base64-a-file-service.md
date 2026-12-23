# 0007 — Los adjuntos base64 se suben a File Service y mail-services no guarda archivos

- **Estado:** Aceptado (2026-12-22). Reemplaza la parte de ADR 0006 sobre base64 guardado en mail-services.
- **Fecha:** 2026-12-22
- **Decide:** usuario (decisión de ES-20)

## Contexto

ADR 0006 pasó los adjuntos a referencias de File Service, pero dejó los adjuntos `contentBase64` guardados en
disco (`Attachments:Path`, `IAttachmentStore`). Eso obliga a mantener una carpeta por nodo (compartida con varias
instancias), un check de salud, una limpieza de archivos huérfanos y permisos en el servidor, para un caso que
File Service ya resuelve con retención, antivirus y control de tipos.

## Decisión

Al aceptar un correo, cada adjunto base64 se sube a File Service con `POST /v1/files` (dueño `mail-service`,
retención `standard`, `Idempotency-Key` determinística) y se guarda como adjunto `fileservice`. mail-services ya no
guarda archivos: se eliminan `IAttachmentStore`, `DiskAttachmentStore`, `Attachments:Path`, el check `storage` y
la limpieza de huérfanos. File Service decide qué tipos acepta; mail-services no mantiene una lista.

## Alternativas consideradas

| Alternativa | Por qué no |
|---|---|
| Seguir guardando base64 en disco | mantiene la carpeta, su permiso, el check y la limpieza; con varias instancias exige carpeta compartida |
| Quitar `contentBase64` del contrato | rompe a los consumidores actuales |
| Validar el tipo de archivo en mail-services | se desincroniza cuando File Service cambie su lista |

## Consecuencias

**Mejora:** mail-services no administra archivos; la retención, el antivirus y los tipos permitidos están en un solo
lugar; un nodo más no necesita disco ni carpeta compartida.

**Empeora o cuesta:** un huérfano en File Service (la subida 1 sale bien y la 2 o el `INSERT` fallan) vive hasta su
retención (`standard`, 30 días), porque no hay borrado desde mail-services; el reintento del consumidor lo reutiliza
con la misma key. Con File Service caído también falla el base64: `503 FILE_SERVICE_UNAVAILABLE`.

**Hay que vigilar:** la key de File Service necesita `files:write`; sin ese permiso toda subida da `503`.
