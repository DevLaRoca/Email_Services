# Pruebas manuales — ES-3: encolado de correos (`/v1/emails`)

Primero la [preparación común](README.md#preparación-común-una-vez-por-terminal).

> **Desde ES-4 la API envía lo que encola.** Para que los correos se queden en `Queued` y estas pruebas den lo
> esperado (cancelar, reintentar, buscar por `Queued`), levanta la API con el envío apagado:
> ```powershell
> $env:Sending__Enabled = "false"; dotnet run --project Mail.Api --launch-profile http
> ```
> En la consola debe aparecer "Worker de envío desactivado". Al terminar: `Remove-Item Env:Sending__Enabled`.

## Datos previos (SQL en `Test_DataInsight`)

- [ ] Plantilla de prueba creada:
  ```sql
  INSERT INTO mail.EmailTemplate ([Key], LegacyTemplateId, Description, Subject, Html, DefaultCc)
  VALUES (N'prueba-es3', 9999, N'Plantilla de prueba ES-3', N'Estado {{MES}}',
          N'<p>Hola {{NOMBRE}}</p>', N'copia@dominio.com');
  ```

## Checklist

### Encolado e idempotencia

- [ ] **1. Correo simple → 202 y queda en cola.**
  ```powershell
  $r1 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "Prueba ES-3"; body = @{ html = "<p>Hola</p>" }; metadata = @{ taskCode = "57" } } "prueba-1"
  $r1.Code; $r1.Json        # 202, status = Queued
  $id1 = $r1.Json.id
  ```
  *Por qué:* es el camino normal de un sistema que pide enviar un correo.

- [ ] **2. Misma `Idempotency-Key` otra vez → 200 con el mismo `id`.**
  ```powershell
  $r2 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "Prueba ES-3"; body = @{ html = "<p>Hola</p>" }; metadata = @{ taskCode = "57" } } "prueba-1"
  $r2.Code; $r2.Json.id -eq $id1   # 200, True
  ```
  *Por qué:* si Tareas reintenta el mismo pedido, no se duplica el correo.

- [ ] **3. Consultar → muestra el estado y no trae el cuerpo.**
  ```powershell
  Get-Mail $id1             # status = Queued, sin campo body
  ```

- [ ] **4. Sin `Idempotency-Key` → 400 `IDEMPOTENCY_KEY_REQUIRED`.**
  ```powershell
  (Invoke-WebRequest $base -Method Post -SkipHttpErrorCheck -Headers @{ 'X-Api-Key' = $key } `
    -ContentType 'application/json' -Body '{"to":["a@ejemplo.com"],"subject":"x","body":{"html":"x"}}').Content
  ```

### Destinatarios

- [ ] **5. Direcciones mezcladas → 202 y la mala queda en `invalidAddresses`.**
  ```powershell
  $r = Send-Mail @{ to = @("ok@ejemplo.com; malo-sin-arroba"); subject = "Mixto"; body = @{ html = "<p>x</p>" } }
  Get-Mail $r.Json.id       # invalidAddresses = ["malo-sin-arroba"]
  ```
  *Por qué:* una dirección mal escrita no debe frenar el envío a las demás.

- [ ] **6. Solo direcciones inválidas → 400 `EMAIL_NO_VALID_RECIPIENTS`.**
  ```powershell
  (Send-Mail @{ to = @("malo"); subject = "x"; body = @{ html = "<p>x</p>" } }).Json
  ```

- [ ] **7. Asunto con salto de línea → 400 `VALIDATION_FAILED`.**
  ```powershell
  (Send-Mail @{ to = @("a@ejemplo.com"); subject = "Hola`r`nBcc: x@evil.com"; body = @{ html = "<p>x</p>" } }).Json
  ```
  *Por qué:* evita que alguien inyecte cabeceras (por ejemplo una copia oculta) a través del asunto.

### Plantillas

- [ ] **8. Plantilla + body propio → el asunto y el CC salen de la plantilla.**
  ```powershell
  $r = Send-Mail @{ to = @("a@ejemplo.com"); template = @{ key = "prueba-es3"; data = @{ MES = "Diciembre" } }; body = @{ html = "<p>Cuerpo propio</p>" } }
  $r.Json.id
  ```
  En SQL: asunto `Estado Diciembre` y `copia@dominio.com` como `Cc`:
  ```sql
  SELECT m.Subject, r.Address, r.Kind FROM mail.EmailMessage m
  JOIN mail.EmailRecipient r ON r.EmailId = m.EmailId WHERE m.EmailId = '<id>';
  ```

- [ ] **9. Plantilla sin body (por `legacyId`) → el cuerpo se arma con la plantilla y el HTML del dato se codifica.**
  ```powershell
  $r = Send-Mail @{ to = @("a@ejemplo.com"); template = @{ legacyId = 9999; data = @{ MES = "Dic"; NOMBRE = "<b>Ana</b>" } } }
  ```
  En SQL, `Body` = `<p>Hola &lt;b&gt;Ana&lt;/b&gt;</p>`.
  *Por qué:* un dato con HTML no puede alterar el correo.

- [ ] **10. Falta un dato de la plantilla → 400 `TEMPLATE_DATA_MISSING` con `missingKeys: ["NOMBRE"]`.**
  ```powershell
  (Send-Mail @{ to = @("a@ejemplo.com"); template = @{ legacyId = 9999; data = @{ MES = "Dic" } } }).Json
  ```

- [ ] **11. Plantilla inexistente → 400 `TEMPLATE_NOT_FOUND`.**
  ```powershell
  (Send-Mail @{ to = @("a@ejemplo.com"); template = @{ key = "no-existe" } }).Json
  ```

### Adjuntos

- [ ] **12. Adjunto en base64 → 202 y el archivo queda en disco.**
  ```powershell
  $r = Send-Mail @{ to = @("a@ejemplo.com"); subject = "Adjunto"; body = @{ html = "<p>x</p>" }; attachments = @(@{ fileName = "nota.txt"; contentType = "text/plain"; contentBase64 = "SG9sYQ==" }) }
  $r.Code
  ```
  El archivo queda en `Mail.Api/bin/Debug/net10.0/attachments/AAAA/MM/…/00-nota.txt` con el texto "Hola".

- [ ] **13. Adjunto por multipart (archivo real) → 202.**
  ```powershell
  $json = @{ to = @("a@ejemplo.com"); subject = "Multipart"; body = @{ html = "<p>x</p>" } } | ConvertTo-Json -Depth 5
  (Invoke-WebRequest $base -Method Post -SkipHttpErrorCheck `
    -Headers @{ 'X-Api-Key' = $key; 'Idempotency-Key' = [guid]::NewGuid() } `
    -Form @{ email = $json; file1 = Get-Item .\README.md }).StatusCode
  ```
  Si no hay `README.md` en la carpeta, usa cualquier archivo pequeño.

### Búsqueda, cancelar y reintentar

- [ ] **14. Búsqueda por estado y metadata → incluye el correo de la prueba 1 y trae `total`.**
  ```powershell
  (Call-Api "?status=Queued&metadata.taskCode=57&pageSize=2").Json
  ```

- [ ] **15. Cancelar dos veces → 200 `Cancelled` y luego 409 `EMAIL_INVALID_STATE`.**
  ```powershell
  (Call-Api "/$id1/cancel" Post).Json.status   # Cancelled
  (Call-Api "/$id1/cancel" Post).Json.code     # EMAIL_INVALID_STATE
  ```

- [ ] **16. Reintentar un correo que no falló → 409 `EMAIL_INVALID_STATE`.**
  ```powershell
  $r = Send-Mail @{ to = @("a@ejemplo.com"); subject = "Para reintentar"; body = @{ html = "<p>x</p>" } }
  (Call-Api "/$($r.Json.id)/retry" Post).Json.code
  ```

### Seguridad

- [ ] **17. Sin key → 401 `AUTH_INVALID_KEY`.**
  ```powershell
  (Call-Api "" Get -NoKey).Code   # 401
  ```

## Revisar en la base

```sql
SELECT TOP 10 EmailId, Status, Subject, IdempotencyKey, Metadata, CreatedAt
FROM mail.EmailMessage WHERE SourceApp = N'dev-local' ORDER BY CreatedAt DESC;

SELECT EmailId, Address, Kind, Status FROM mail.EmailRecipient
WHERE EmailId IN (SELECT TOP 5 EmailId FROM mail.EmailMessage ORDER BY CreatedAt DESC);
```

## No se prueba a mano

- **Aislamiento entre apps:** `dev-local` es admin y ve todos los correos; hace falta una key sin `admin`. Lo cubren los tests automáticos.
- **Límite de 600 pedidos por minuto:** lo cubren los tests automáticos.

## Limpieza

- [ ] Borrar los datos de prueba:
  ```sql
  DELETE FROM mail.EmailMessage WHERE SourceApp = N'dev-local';
  DELETE FROM mail.EmailTemplate WHERE [Key] = N'prueba-es3';
  ```
  Destinatarios, adjuntos e intentos se borran en cascada. Los archivos en disco (`attachments/`) se borran a mano.
- [ ] Quitar la variable si la usaste: `Remove-Item Env:Sending__Enabled`.
