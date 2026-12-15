# Pruebas manuales — ES-6: salud, métricas y limpieza

Sigue este archivo de arriba abajo, sin saltar a otros, y marca cada casilla al terminar el paso.

## Qué se está probando

1. **`/health/ready`.** Es el endpoint que va a consultar Uptime Kuma cada 60 s para avisar a IT. Revisa tres cosas:
   - `database`: la base de datos responde.
   - `smtp`: el servidor de correo acepta conexión y credenciales. El resultado se guarda 30 s para no conectarse en cada consulta.
   - `queue`: no hay correos esperando más de 15 min (900 s) después de su hora de envío.

   Si todo está bien responde **200**. Si algo falla responde **503**, con el detalle de qué falló. El texto del error es fijo; el detalle técnico queda en el log.
2. **`/metrics`.** Son los contadores que leerá Prometheus/Grafana: correos encolados, enviados y fallidos por aplicación, el tamaño de la cola y la duración del envío.
3. **Limpieza diaria (retención).** No se prueba a mano; ver "Lo que no se prueba a mano" al final.

Los dos endpoints **no piden API key**: Uptime Kuma y Prometheus no la mandan.

## Qué vas a usar

| Nombre en este documento | Qué es |
|---|---|
| **Terminal 1** | Una ventana de PowerShell 7 donde corre la API. Se queda abierta mostrando el log. |
| **Terminal 2** | Otra ventana de PowerShell 7, abierta en la raíz del repo, donde escribes los comandos de prueba. |
| **SQL** | SQL Server Management Studio (o Azure Data Studio) conectado a la base **`Test_DataInsight`**. |
| **Navegador** | Cualquiera, para ver `/metrics`. |

> ⚠️ Mientras pruebes, `TestMode:RedirectTo` tiene que tener tu correo. Si quedara vacío, la API enviaría a los
> destinatarios reales del pedido.

---

## Preparación

### P1. Limpiar la cola

- [x] **Dónde:** SQL.

  Un correo viejo que haya quedado en cola haría fallar el check `queue` desde el principio.
  ```sql
  DELETE FROM mail.EmailMessage WHERE SourceApp = N'dev-local' AND Status IN ('Queued', 'Sending');
  ```
  Comprueba que no quedan pendientes de **ninguna** app. Debe dar 0:
  ```sql
  SELECT COUNT(*) FROM mail.EmailMessage WHERE Status = 'Queued' AND NextAttemptAt < DATEADD(minute, -15, SYSUTCDATETIME());
  ```
  Si da más de 0, son correos de otra app. Anota cuántos y avísame **antes** de borrarlos, porque no son tuyos.

### P2. Levantar la API

- [x] **Dónde:** Terminal 1, en la raíz del repo.

  Detén cualquier API que esté corriendo (`Ctrl+C`) para que tome el código nuevo. Luego:
  ```powershell
  dotnet run --project Mail.Api --launch-profile http
  ```
  Espera `Now listening on: http://localhost:5031`. **No cierres esta terminal.**

  **Si sale `Failed to bind to address http://127.0.0.1:5031: address already in use`:** hay otra API corriendo (otra
  terminal sin `Ctrl+C`, Visual Studio o Rider). Los errores `ObjectDisposedException` que salen después son
  consecuencia de eso; ignóralos. Para encontrarla:
  ```powershell
  Get-Process -Id (Get-NetTCPConnection -LocalPort 5031 -State Listen).OwningProcess | Select-Object Id, ProcessName, Path
  ```
  Si es `Mail.Api` o `dotnet`, haz `Ctrl+C` en su terminal o `Stop-Process -Id <Id>`, y vuelve a correr `dotnet run`.
  Si es otro programa, no lo cierres: avisa.
  Lo mismo aplica en las pruebas 3, 4 y 5, que reinician la API: siempre `Ctrl+C` antes de volver a correr `dotnet run`.

### P3. Cargar la key y las funciones de ayuda

- [ ] **Dónde:** Terminal 2, en la raíz del repo. Hazlo antes de las pruebas y cada vez que abras una Terminal 2 nueva.

  1. Lee la key `dev-local` de tus user-secrets (no se muestra en pantalla):
     ```powershell
     $base = "http://localhost:5031"
     $key  = [string]((dotnet user-secrets list --project Mail.Api) -match '^Scalar:ApiKey = ' -replace '^Scalar:ApiKey = ','')
     $key.Length
     ```
     Debe mostrar **43**. Si muestra 0, no estás en la raíz del repo o falta el secret `Scalar:ApiKey`.

     > ⚠️ En ES-6, `$base` es `http://localhost:5031`, **sin** `/v1/emails`. Si reusas una terminal de las pruebas de
     > ES-4 o ES-5, vuelve a correr este paso: con el `$base` viejo, `Get-Ready` llama a `/v1/emails/health/ready` y
     > responde **401 `AUTH_INVALID_KEY`**.
  2. Crea las funciones. Copia el bloque completo:
     ```powershell
     # Las respuestas de error (application/problem+json) llegan como bytes: se pasan a texto antes de leerlas.
     function Read-Body($r) { if ($r.Content -is [byte[]]) { [Text.Encoding]::UTF8.GetString($r.Content) } else { $r.Content } }
     function Get-Ready {
       $r = Invoke-WebRequest "$base/health/ready" -SkipHttpErrorCheck
       "HTTP $([int]$r.StatusCode)"
       Read-Body $r | ConvertFrom-Json | ConvertTo-Json -Depth 5
     }
     function Send-Mail($body) {
       $r = Invoke-WebRequest "$base/v1/emails" -Method Post -SkipHttpErrorCheck `
         -Headers @{ 'X-Api-Key' = $key; 'Idempotency-Key' = [guid]::NewGuid().ToString() } `
         -ContentType 'application/json' -Body ($body | ConvertTo-Json -Depth 5)
       [pscustomobject]@{ Code = [int]$r.StatusCode; Json = if ($r.Content) { Read-Body $r | ConvertFrom-Json } }
     }
     function Get-Metrics($filtro = 'mail_') {
       (Invoke-WebRequest "$base/metrics").Content -split "`n" | Where-Object { $_ -match "^$filtro" }
     }
     ```

---

## Pruebas

### 1. Todo sano → 200

- [x] **Qué comprueba:** con base, SMTP y cola bien, `/health/ready` responde 200 y muestra los tres checks.

  **Dónde:** Terminal 2.
  ```powershell
  Get-Ready
  ```

  **Resultado esperado:**
  - `HTTP 200`
  - `"status": "Healthy"`
  - En `checks`, los tres (`database`, `smtp`, `queue`) con `"status": "Healthy"` y un `ms`.
  - `queue` trae además `oldestPendingSeconds` (normalmente 0).
  - `"version": "0.1.0"`

  **Si no pasa:**
  - Si `smtp` sale `Unhealthy`, el `error` dice el motivo con un código; por ejemplo, `SMTP_AUTH: Error de autenticación…` indica credenciales vencidas. El detalle técnico está en la Terminal 1, en la línea `Health check SMTP falló`.
  - Si `queue` sale `Unhealthy`, vuelve a P1.

### 2. Prueba SMTP guardada 30 s

- [x] **Qué comprueba:** dos consultas seguidas no se conectan dos veces al SMTP; la segunda usa el resultado guardado.

  **Dónde:** Terminal 2.
  ```powershell
  (Get-Ready | Select-Object -Skip 1 | ConvertFrom-Json).checks.smtp.ms
  (Get-Ready | Select-Object -Skip 1 | ConvertFrom-Json).checks.smtp.ms
  Start-Sleep 31
  (Get-Ready | Select-Object -Skip 1 | ConvertFrom-Json).checks.smtp.ms
  ```

  **Resultado esperado:**
  - Los dos primeros números son **iguales**: es el mismo resultado guardado.
  - El tercero, después de 31 s, normalmente es **distinto**: se volvió a probar la conexión.

  Si el primero y el segundo coinciden, la prueba pasa, aunque el tercero salga igual por casualidad.

### 3. SMTP inválido → 503

- [x] **Qué comprueba:** si el servidor de correo no responde, `/health/ready` da 503 y dice que el fallo es SMTP. Así Uptime Kuma podrá avisar a IT.

  **Dónde:** Terminal 1 y Terminal 2.

  1. **Terminal 1:** `Ctrl+C`. Levanta la API con un host que no existe. La variable de entorno pisa tus user-secrets solo en esta terminal; no cambia nada guardado:
     ```powershell
     $env:Smtp__Host = "smtp.no-existe.invalid"
     dotnet run --project Mail.Api --launch-profile http
     ```
  2. **Terminal 2:**
     ```powershell
     Get-Ready
     ```
     **Esperado:**
     - `HTTP 503` y `"status": "Unhealthy"`.
     - En `smtp`: `"status": "Unhealthy"` y `"error": "SMTP_CONNECTION: No se pudo conectar con el servidor de correo"`.
     - `database` y `queue` siguen en `Healthy`.
     - La respuesta tarda hasta ~10 s, que es el tiempo límite de la prueba SMTP.
  3. **Terminal 1:** debe aparecer `Health check SMTP falló` con el detalle técnico. Ese detalle es solo para el log; no sale en la respuesta.
  4. **Restaurar — Terminal 1:** `Ctrl+C` y:
     ```powershell
     Remove-Item Env:Smtp__Host
     dotnet run --project Mail.Api --launch-profile http
     ```
     Repite `Get-Ready` en la Terminal 2: debe volver a `HTTP 200`.

### 4. SMTP sin configurar → 503

- [x] **Qué comprueba:** si alguien despliega el servicio sin `Smtp:Host`, `/health/ready` lo marca como falla.

  **Dónde:** Terminal 1 y Terminal 2.

  1. **Terminal 1:** `Ctrl+C` y:
     ```powershell
     $env:Smtp__Host = ""
     dotnet run --project Mail.Api --launch-profile http
     ```
     En el log debe aparecer que el worker de envío no arranca, porque no hay host.
  2. **Terminal 2:** `Get-Ready`.

     **Esperado:** `HTTP 503`, con `smtp` en `"error": "SMTP no configurado"`.
  3. **Restaurar — Terminal 1:** `Ctrl+C` y:
     ```powershell
     Remove-Item Env:Smtp__Host
     dotnet run --project Mail.Api --launch-profile http
     ```

### 5. Cola atascada → 503

- [x] **Qué comprueba:** si hay correos esperando más de 15 min sin enviarse, por ejemplo porque el worker está detenido, `/health/ready` da 503.

  **Dónde:** Terminal 1, Terminal 2 y SQL.

  1. **Terminal 1:** `Ctrl+C`. Levanta la API con el worker apagado, para que el correo se quede en cola:
     ```powershell
     $env:Sending__Enabled = "false"
     dotnet run --project Mail.Api --launch-profile http
     ```
  2. **Terminal 2:** encola un correo:
     ```powershell
     $r5 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-6 prueba 5"; body = @{ html = "<p>Cola atascada</p>" } }
     $r5.Code; $r5.Json.id
     ```
     Debe mostrar `202` y un id.
  3. **SQL:** simula que ese correo lleva 20 minutos esperando. Pega el id del paso anterior:
     ```sql
     UPDATE mail.EmailMessage SET NextAttemptAt = DATEADD(minute, -20, SYSUTCDATETIME())
     WHERE EmailId = '<id del paso 2>';
     ```
  4. **Terminal 2:** `Get-Ready`.

     **Esperado:**
     - `HTTP 503`.
     - En `queue`: `"status": "Unhealthy"`, `oldestPendingSeconds` cerca de **1200** y `"error": "Hay correos sin enviar desde hace … s"`.
  5. **Restaurar:**
     - **SQL:** borra el correo de prueba:
       ```sql
       DELETE FROM mail.EmailMessage WHERE EmailId = '<id del paso 2>';
       ```
     - **Terminal 1:** `Ctrl+C` y:
       ```powershell
       Remove-Item Env:Sending__Enabled
       dotnet run --project Mail.Api --launch-profile http
       ```
     - **Terminal 2:** `Get-Ready` → `HTTP 200`.

### 6. Métricas después de enviar un correo

- [x] **Qué comprueba:** `/metrics` cuenta lo encolado y lo enviado por aplicación.

  **Dónde:** Terminal 2, luego el navegador.

  1. Envía un correo y espera a que salga:
     ```powershell
     $r6 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-6 prueba 6"; body = @{ html = "<p>Métricas</p>" } }
     Start-Sleep 20
     Get-Metrics
     ```
     Las métricas de la cola se refrescan cada 15 s, por eso se esperan 20.

  **Resultado esperado.** Entre las líneas que salen deben estar:
  - `mail_enqueued_total{sourceApp="dev-local"} 1`
  - `mail_sent_total{sourceApp="dev-local"} 1`
  - `mail_queue_pending{priority="Normal"} 0` (y lo mismo para `High` y `Low`)
  - `mail_queue_oldest_seconds 0`
  - líneas `mail_send_duration_ms_bucket{...}`, `mail_send_duration_ms_count 1` y `mail_send_duration_ms_sum`

  Los números son contadores desde que arrancó la API. Si enviaste otros correos sin reiniciarla, salen más altos; lo importante es que `sent` haya subido.

  2. **Navegador:** abre `http://localhost:5031/metrics`. Debe verse el mismo texto, sin pedir API key. También aparecen métricas `http_server_request_duration_seconds…` de ASP.NET Core; son normales.

### 7. Métrica de fallidos con código

- [x] **Qué comprueba:** un correo que falla se cuenta con su código de error. Así Grafana podrá mostrar los errores por código.

  **Dónde:** Terminal 2.

  Usa un adjunto de reporte que no existe; falla de inmediato y sin reintentos, como la prueba 8 de ES-5:
  ```powershell
  Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-6 prueba 7"; body = @{ html = "<p>x</p>" }; attachments = @(@{ fileName = "NoExiste.pdf"; renderId = "no-existe-999" }) } | Out-Null
  Start-Sleep 10
  Get-Metrics 'mail_failed'
  ```

  **Resultado esperado:** `mail_failed_total{errorCode="ATTACHMENT_UNAVAILABLE",sourceApp="dev-local"} 1`.

### 8. Reintentar un correo fallido sigue funcionando

- [x] **Qué comprueba:** el cambio de `EMAIL_PURGED` no rompe el reintento normal. Un fallido que conserva su contenido se puede volver a encolar.

  **Dónde:** Terminal 2.
  ```powershell
  $f = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-6 prueba 8"; body = @{ html = "<p>x</p>" }; attachments = @(@{ fileName = "NoExiste.pdf"; renderId = "no-existe-999" }) }
  Start-Sleep 10
  $r = Invoke-WebRequest "$base/v1/emails/$($f.Json.id)/retry" -Method Post -SkipHttpErrorCheck -Headers @{ 'X-Api-Key' = $key }
  [int]$r.StatusCode
  ($r.Content | ConvertFrom-Json).status
  ```

  **Resultado esperado:** `200` y `Queued`. Luego vuelve a fallar por el mismo adjunto, lo cual es correcto. El 409 `EMAIL_PURGED` solo sale si al correo ya se le borró el contenido, y eso no pasa con los fallidos: la limpieza los conserva.

---

## Lo que no se prueba a mano

- **La limpieza diaria (retención).** Corre a las 2:00, hora del servidor. Lo cubre el test automático
  `RetentionJobTests.Limpieza_AplicaLasReglasYEsIdempotente` sobre una base temporal (LocalDB), que comprueba:
  - un enviado de 31 días pierde el cuerpo y los adjuntos;
  - uno de 29 días no cambia;
  - un fallido de 31 días conserva todo;
  - uno de 366 días se borra completo;
  - un archivo huérfano de 2 días se borra y uno de 1 hora se conserva;
  - correr la limpieza dos veces no hace nada la segunda.

  No se prueba contra `Test_DataInsight` porque borraría datos de **todas** las apps de esa base.

  > ⚠️ Si dejas tu API local corriendo contra `Test_DataInsight` a las 2:00, la limpieza **sí corre** ahí. Para evitarlo en tu máquina:
  > `dotnet user-secrets set Retention:Enabled false --project Mail.Api`
- **Reintento de un correo purgado (409 `EMAIL_PURGED`).** Con las reglas actuales un fallido nunca pierde su cuerpo, así que no se puede provocar sin tocar la base a mano. Lo cubre el test `EmailsQueryTests.Retry_DeFailedPurgado_409EmailPurged`.
- **Alertas a IT (Uptime Kuma → Teams), dashboard de Grafana y restringir `/metrics` por red:** son parte de ES-9.

## Al terminar

- [x] **Terminal 1:** confirma que no quedó ninguna variable de prueba. No debe mostrar nada:
  ```powershell
  Get-ChildItem Env: | Where-Object Name -in 'Smtp__Host','Sending__Enabled'
  ```
- [x] **SQL:** borra los correos de prueba:
  ```sql
  DELETE FROM mail.EmailMessage WHERE SourceApp = N'dev-local' AND Subject LIKE N'%ES-6 prueba%';
  ```
