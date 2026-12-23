# Pruebas manuales — ES-4: worker y envío SMTP

Este archivo se sigue de arriba abajo, sin saltar a otros. Marca cada casilla al terminar el paso.

## Qué se está probando

1. Un sistema (Tareas, el portal, etc.) pide enviar un correo con `POST /v1/emails`. La API lo guarda en la base
   con estado **`Queued`** (en cola) y responde enseguida.
2. Dentro de la misma API corre un proceso de fondo, el **worker**. Cada 5 segundos busca correos en cola, toma un
   lote, abre **una** conexión con el servidor SMTP (el servidor de correo de la empresa), envía los correos del
   lote uno por uno y cierra la conexión.
3. Cada correo termina en uno de estos estados:
   - **`Sent`**: enviado.
   - **`PartiallySent`**: enviado, pero el servidor rechazó a algún destinatario.
   - **`Queued`** otra vez: falló por algo pasajero (servidor caído, tiempo agotado). Se reintenta solo a los
     1 min, 5 min, 30 min, 2 h y 6 h.
   - **`Failed`**: falló por algo que no se arregla reintentando (contraseña mala, dirección rechazada, error
     desconocido), o se agotaron los 6 intentos.
4. **Modo prueba:** como `TestMode:RedirectTo` tiene tu correo, **todo** se envía solo a ti, aunque el pedido diga
   otras direcciones. El asunto lleva `[PRUEBA]` y el cuerpo, arriba, un recuadro rojo/amarillo que dice
   "CORREO DE PRUEBA — ambiente Development" con la lista de destinatarios originales.

## Qué vas a usar

| Nombre en este documento | Qué es |
|---|---|
| **Terminal 1** | Una ventana de PowerShell 7 donde corre la API. Se queda abierta mostrando el log. |
| **Terminal 2** | Otra ventana de PowerShell 7, abierta en la raíz del repo, donde escribes los comandos de prueba. |
| **SQL** | SQL Server Management Studio (o Azure Data Studio) conectado a la base **`Test_DataInsight`**. |
| **Tu correo** | La bandeja de la dirección que pusiste en `TestMode:RedirectTo`. |

> ⚠️ Mientras pruebes, `TestMode:RedirectTo` tiene que tener tu correo. Si quedara vacío, la API enviaría a los
> destinatarios reales del pedido.

---

## Preparación

### P1. Limpiar la cola

- [x] **Dónde:** SQL.

  Si quedaron correos en cola de pruebas anteriores, el worker los enviaría todos al arrancar. Bórralos:
  ```sql
  DELETE FROM mail.EmailMessage WHERE SourceApp = N'dev-local' AND Status IN ('Queued', 'Sending');
  ```
  Destinatarios, adjuntos e intentos de esos correos se borran solos (en cascada).

### P2. Levantar la API

- [x] **Dónde:** Terminal 1, en la raíz del repo.

  1. Si en esta terminal corriste antes las pruebas de ES-3 con el envío apagado, quita esa variable
     (si no existe, el comando da un error que puedes ignorar):
     ```powershell
     Remove-Item Env:Sending__Enabled
     ```
  2. Levanta la API:
     ```powershell
     dotnet run --project Mail.Api --launch-profile http
     ```
  3. Espera a ver `Now listening on: http://localhost:5031`. **No cierres esta terminal**: si la cierras, la API se apaga.

### P3. Confirmar que el worker arrancó

- [x] **Dónde:** Terminal 1 (solo mirar).

  En el log **no** debe aparecer `Worker de envío desactivado`. Si aparece, falta `Smtp:Host` en tus user-secrets o
  la variable `Sending__Enabled` sigue en `false` (repite P2).

### P4. Cargar la key y las funciones de ayuda

- [x] **Dónde:** Terminal 2, en la raíz del repo (`...\Email_Services`).

  Este paso **es obligatorio** antes de cualquier prueba, y hay que repetirlo cada vez que abras una Terminal 2
  nueva: las variables y funciones de PowerShell viven solo en la ventana donde se crearon.

  1. Guarda la dirección base de la API y lee la key `dev-local` de tus user-secrets (no se muestra en pantalla):
     ```powershell
     $base = "http://localhost:5031/v1/emails"
     $key  = [string]((dotnet user-secrets list --project Mail.Api) -match '^Scalar:ApiKey = ' -replace '^Scalar:ApiKey = ','')
     $key.Length
     ```
     Debe mostrar **43**.
     - Si muestra **0**: no estás en la raíz del repo (`cd` a `...\Email_Services`) o falta el secret `Scalar:ApiKey`.

  2. Crea las funciones que usan las pruebas. Copia y pega el bloque completo:
     ```powershell
     # Send-Mail: envía un correo a la API. Devuelve Code (código HTTP) y Json (respuesta).
     function Send-Mail($body, $idem = [guid]::NewGuid().ToString()) {
       $r = Invoke-WebRequest $base -Method Post -SkipHttpErrorCheck `
         -Headers @{ 'X-Api-Key' = $key; 'Idempotency-Key' = $idem } `
         -ContentType 'application/json' -Body ($body | ConvertTo-Json -Depth 5)
       [pscustomobject]@{ Code = [int]$r.StatusCode; Json = if ($r.Content) { $r.Content | ConvertFrom-Json } }
     }

     # Call-Api: GET o POST a /v1/emails + la ruta que le pases ("/{id}", "/{id}/retry", ...).
     function Call-Api($path = "", $method = "Get", [switch]$NoKey) {
       $headers = if ($NoKey) { @{} } else { @{ 'X-Api-Key' = $key } }
       $r = Invoke-WebRequest "$base$path" -Method $method -SkipHttpErrorCheck -Headers $headers
       [pscustomobject]@{ Code = [int]$r.StatusCode; Json = if ($r.Content) { $r.Content | ConvertFrom-Json } }
     }

     # Get-Mail: muestra el estado de un correo por su id.
     function Get-Mail($id) { (Call-Api "/$id").Json | ConvertTo-Json -Depth 5 }
     ```
  3. Comprueba que la key funciona. Pide la lista de correos:
     ```powershell
     (Call-Api "?pageSize=1").Code
     ```
     Debe mostrar **200**.
     - Si muestra **401**: la key no coincide con la registrada en la base. Revisa que `ConnectionStrings:Mail`
       apunte a `Test_DataInsight`, donde se dio de alta `dev-local`.
     - Si da un error de conexión: la API de la Terminal 1 no está corriendo.

### P5. Consulta de apoyo

Varias pruebas piden "mirar los intentos". Es esta consulta; déjala abierta en SQL para volver a ejecutarla:
```sql
SELECT TOP 10 m.Subject, m.Status, m.Attempts, a.StartedAt, a.ElapsedMs, a.Result, a.ErrorCode, a.SmtpStatus
FROM mail.EmailAttempt a JOIN mail.EmailMessage m ON m.EmailId = a.EmailId
ORDER BY a.StartedAt DESC;
```
Columnas: `StartedAt` = cuándo se intentó (hora UTC); `ElapsedMs` = cuánto tardó; `Result` = resultado
(`Sent`, `PartiallySent`, `TransientError` = error pasajero, `PermanentError` = error permanente); `ErrorCode` = código del error; `SmtpStatus` = respuesta del servidor.

---

## Pruebas

### 1. Envío básico

- [x] **Qué comprueba:** que un correo encolado se envía, llega solo a ti y se ve claramente que es una prueba.

  **Dónde:** Terminal 2, luego tu correo.

  1. Envía el pedido. `cliente@ejemplo.com` es inventada: no recibe nada, el correo te llega a ti.
     ```powershell
     $r1 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "Prueba 1"; body = @{ html = "<p>Hola</p>" } }
     $r1.Code; $r1.Json
     ```
     Debe mostrar `202` y un `id` con `status : Queued`. Se guarda en `$r1`.
  2. Espera unos segundos a que el worker lo tome y consulta el estado:
     ```powershell
     $id1 = $r1.Json.id
     Start-Sleep 10; Get-Mail $id1
     ```

  **Resultado esperado:**
  - En la respuesta: `status: Sent`, `attempts: 1`, `testMode.active: true`, `sentTo: ["cliente@ejemplo.com"]`.
  - En tu correo:
    - asunto `[PRUEBA] Prueba 1`;
    - arriba del texto, un recuadro rojo/amarillo con "CORREO DE PRUEBA — ambiente Development" y
      "Para: cliente@ejemplo.com";
    - remitente: la dirección de tu `Smtp:FromAddress`.
  - En la Terminal 1: líneas `Conexión SMTP abierta con …` y `Conexión SMTP cerrada tras 1 correos`.

  **Si no pasa:**
  - Sigue en `Queued` después de 10 s: el worker no está corriendo (repite P3).
  - Queda en `Failed`: mira `lastError.code` y sigue la prueba 7 u 8 según el código.
  - Queda en `Failed` con `SMTP_REJECTED`: mira el detalle del servidor en SQL:
    ```sql
    SELECT SmtpStatus, ErrorMessage FROM mail.EmailAttempt WHERE EmailId = '<id>';
    ```
    Si dice `SendAsDenied … not allowed to send as …`, el remitente (`Smtp:FromAddress`) no es la cuenta con la que
    se autentica (`Smtp:User`). Pon en `Smtp:FromAddress` la misma cuenta de `Smtp:User`, reinicia la API y
    reintenta el correo con `(Call-Api "/$id1/retry" Post).Json.status`.
  - No llega a tu correo pero dice `Sent`: revisa spam y que `TestMode:RedirectTo` sea tu dirección.

### 2. Varios destinatarios, CC y CCO

- [x] **Qué comprueba:** que en modo prueba nadie más recibe nada, ni en copia, y que tú ves a quién iba dirigido.

  **Dónde:** Terminal 2, luego tu correo.

  1. Envía a dos destinatarios, uno en copia (CC) y uno en copia oculta (CCO):
     ```powershell
     $r2 = Send-Mail @{ to = @("a@ejemplo.com","b@ejemplo.com"); cc = @("c@ejemplo.com"); bcc = @("d@ejemplo.com"); subject = "Prueba 2"; body = @{ html = "<p>Copias</p>" } }
     Start-Sleep 10; Get-Mail $r2.Json.id
     ```

  **Resultado esperado:**
  - Te llega **un solo** correo, sin CC ni CCO en la cabecera.
  - El recuadro lista "Para: a@ejemplo.com; b@ejemplo.com", "CC: c@ejemplo.com" y "CCO: d@ejemplo.com".
  - En la respuesta: `status: Sent` y `sentTo` con las 4 direcciones.

### 3. Una sola conexión para varios correos

- [x] **Qué comprueba:** que el worker no abre una conexión por cada correo, sino una por lote (es más rápido y no
  satura al servidor).

  **Dónde:** Terminal 2, luego Terminal 1 y SQL.

  1. Envía 5 correos seguidos (el `| Out-Null` solo oculta las respuestas):
     ```powershell
     1..5 | % { Send-Mail @{ to = @("lote$_@ejemplo.com"); subject = "Lote $_"; body = @{ html = "<p>$_</p>" } } | Out-Null }
     ```
  2. Espera 15 segundos.

  **Resultado esperado:**
  - Te llegan los 5 (`[PRUEBA] Lote 1` … `Lote 5`).
  - En la Terminal 1: **una** línea `Conexión SMTP abierta` y después `Conexión SMTP cerrada tras 5 correos`.
    Si el worker tomó los correos en dos vueltas, verás dos aperturas (por ejemplo, "tras 2" y "tras 3"): también es correcto.
  - En la consulta P5: el primer "Lote" tiene el `ElapsedMs` más alto (incluye conectar y autenticarse) y los demás, más bajo.

### 4. Prioridad alta primero

- [x] **Qué comprueba:** que un correo marcado como urgente sale antes que los normales que ya estaban en cola
  (por ejemplo, una alerta operativa).

  **Dónde:** Terminal 2, luego SQL.

  1. Envía 3 normales y luego 1 urgente, sin pausa entre ellos:
     ```powershell
     1..3 | % { Send-Mail @{ to = @("n$_@ejemplo.com"); subject = "Normal $_"; body = @{ html = "<p>n</p>" } } | Out-Null }
     Send-Mail @{ to = @("urgente@ejemplo.com"); subject = "URGENTE"; priority = "high"; body = @{ html = "<p>alta</p>" } } | Out-Null
     ```
  2. Espera 15 segundos y ejecuta la consulta P5.

  **Resultado esperado:** "URGENTE" tiene el `StartedAt` más temprano de los cuatro, aunque se pidió último.

  **Si no pasa:** si el worker tomó los 3 normales antes de que llegara el urgente (vuelta de 5 s justo entre
  medio), "URGENTE" sale después. Repite la prueba: lo que cuenta es que, dentro de un mismo lote, va primero.

### 5. Adjunto

- [x] **Qué comprueba:** que los archivos adjuntos llegan completos.

  **Dónde:** Terminal 2, luego tu correo.

  1. Convierte un texto a base64 (el formato en que la API recibe archivos dentro del JSON) y envíalo como adjunto:
     ```powershell
     $b64 = [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes("contenido de prueba"))
     Send-Mail @{ to = @("x@ejemplo.com"); subject = "Prueba 5 adjunto"; body = @{ html = "<p>Adjunto</p>" }; attachments = @(@{ fileName = "prueba.txt"; contentType = "text/plain"; contentBase64 = $b64 }) } | Out-Null
     ```

  **Resultado esperado:** llega `[PRUEBA] Prueba 5 adjunto` con el archivo `prueba.txt`; al abrirlo dice "contenido de prueba".

### 6. Correo confidencial

- [ ] **Qué comprueba:** que un correo marcado como sensible no deja su contenido guardado en la base después de enviarse.

  **Dónde:** Terminal 2, luego tu correo y SQL.

  1. Envía con `sensitive = $true`:
     ```powershell
     Send-Mail @{ to = @("x@ejemplo.com"); subject = "Prueba 6 confidencial"; sensitive = $true; body = @{ html = "<p>Secreto</p>" } } | Out-Null
     ```
  2. Espera 10 segundos y consulta en SQL:
     ```sql
     SELECT Status, Body FROM mail.EmailMessage WHERE Subject = N'Prueba 6 confidencial';
     ```

  **Resultado esperado:** el correo te llega con "Secreto"; en SQL, `Status = Sent` y `Body = NULL`.

### 7. Contraseña incorrecta

- [x] **Qué comprueba:** que un error que no se arregla reintentando falla de inmediato, y que la respuesta de la
  API no muestra el texto interno del servidor.

  **Dónde:** Terminal 1, Terminal 2 y SQL.

  1. **Terminal 1:** detén la API con `Ctrl+C`.
  2. **Terminal 1:** pon una contraseña incorrecta (los user-secrets se leen al arrancar):
     ```powershell
     dotnet user-secrets set Smtp:Password "incorrecta" --project Mail.Api
     ```
  3. **Terminal 1:** levanta la API otra vez:
     ```powershell
     dotnet run --project Mail.Api --launch-profile http
     ```
  4. **Terminal 2:** envía y consulta (las funciones de P4 siguen cargadas; no hace falta repetir P4):
     ```powershell
     $r7 = Send-Mail @{ to = @("x@ejemplo.com"); subject = "Prueba 7"; body = @{ html = "<p>x</p>" } }
     $id7 = $r7.Json.id
     Start-Sleep 10; Get-Mail $id7
     ```
  5. **SQL:** ejecuta la consulta P5.

  **Resultado esperado:**
  - En la respuesta: `status: Failed`, `attempts: 1`, `lastError.code: SMTP_AUTH` y `lastError.message` con un
    texto fijo en español (no el mensaje en inglés del servidor).
  - En SQL, la fila de "Prueba 7": `Result = PermanentError`, `ErrorCode = SMTP_AUTH`. El detalle del servidor queda solo en
    `mail.EmailAttempt.ErrorMessage`.
  - No te llega ningún correo.

  6. **Restaurar (obligatorio):**
     - **Terminal 1:** `Ctrl+C`, luego
       ```powershell
       dotnet user-secrets set Smtp:Password "<tu contraseña real>" --project Mail.Api
       dotnet run --project Mail.Api --launch-profile http
       ```
     - Guarda `$id7`: se usa en la prueba 9.

### 8. Servidor inalcanzable y reintento automático

- [x] **Qué comprueba:** que si el servidor de correo no responde, el correo no se pierde: queda en cola y sale solo
  cuando el servidor vuelve.

  **Dónde:** Terminal 1, Terminal 2 y SQL.

  1. **Terminal 1:** `Ctrl+C`. Anota tu puerto real (lo vas a restaurar) y pon uno donde no hay nada escuchando:
     ```powershell
     dotnet user-secrets set Smtp:Port "2599" --project Mail.Api
     dotnet run --project Mail.Api --launch-profile http
     ```
  2. **Terminal 2:**
     ```powershell
     $r8 = Send-Mail @{ to = @("x@ejemplo.com"); subject = "Prueba 8"; body = @{ html = "<p>x</p>" } }
     $id8 = $r8.Json.id
     Start-Sleep 15; Get-Mail $id8
     ```
     **Esperado ahora:** `status: Queued`, `attempts: 1`, `lastError.code: SMTP_CONNECTION` (o `SMTP_TIMEOUT`).
     En la Terminal 1, una línea `Conexión SMTP descartada por …`.
  3. **SQL:** comprueba cuándo se reintenta:
     ```sql
     SELECT Status, Attempts, NextAttemptAt, SYSUTCDATETIME() AS Ahora FROM mail.EmailMessage WHERE Subject = N'Prueba 8';
     ```
     **Esperado:** `NextAttemptAt` es aproximadamente 1 minuto después del intento.
  4. **Terminal 1:** `Ctrl+C`, vuelve a poner tu puerto real y levanta la API:
     ```powershell
     dotnet user-secrets set Smtp:Port "<tu puerto real>" --project Mail.Api
     dotnet run --project Mail.Api --launch-profile http
     ```
  5. **Terminal 2:** espera a que pase el minuto y consulta:
     ```powershell
     Start-Sleep 60; Get-Mail $id8
     ```

  **Resultado esperado al final:** `status: Sent`, `attempts: 2`, y te llega `[PRUEBA] Prueba 8`.

### 9. Reintento manual de un correo fallido

- [x] **Qué comprueba:** que alguien puede reenviar a mano un correo `Failed` una vez corregido el problema.

  **Requisito:** haber terminado la prueba 7, incluida la restauración de la contraseña.

  **Dónde:** Terminal 2.

  1. Pide el reintento del correo de la prueba 7:
     ```powershell
     (Call-Api "/$id7/retry" Post).Json.status
     ```
     **Esperado:** `Queued`.
  2. Consulta:
     ```powershell
     Start-Sleep 10; Get-Mail $id7
     ```

  **Resultado esperado:** `status: Sent` y te llega `[PRUEBA] Prueba 7`.

  **Si `$id7` está vacío** (cerraste la Terminal 2): búscalo en SQL y ponlo a mano:
  ```sql
  SELECT EmailId FROM mail.EmailMessage WHERE Subject = N'Prueba 7';
  ```
  ```powershell
  $id7 = "<EmailId de la consulta>"
  ```

### 10. Correo trabado a medio enviar

- [x] **Qué comprueba:** que si la API se cae mientras envía, el correo que quedó a medias vuelve a la cola y se
  envía. (Esto se revisa al arrancar y cada 10 minutos; aquí se fuerza al arrancar para no esperar.)

  **Dónde:** SQL, Terminal 1 y Terminal 2.

  1. **SQL:** simula que "Prueba 1" quedó a medio enviar hace 15 minutos:
     ```sql
     UPDATE mail.EmailMessage SET Status = 'Sending', SendingStartedAt = DATEADD(MINUTE, -15, SYSUTCDATETIME())
     WHERE Subject = N'Prueba 1';
     ```
  2. **Terminal 1:** `Ctrl+C` y levanta la API otra vez.
  3. **Terminal 2:**
     ```powershell
     Start-Sleep 10; Get-Mail $id1
     ```

  **Resultado esperado:**
  - En la Terminal 1, al arrancar: `Correos huérfanos devueltos a la cola: 1`.
  - Te llega otra vez `[PRUEBA] Prueba 1`.
  - En la respuesta: `status: Sent`, `attempts: 2`.

### 11. Envío apagado

- [x] **Qué comprueba:** que se puede apagar el envío (por ejemplo, durante un mantenimiento del servidor de
  correo) sin perder los pedidos: quedan en cola.

  **Dónde:** Terminal 1 y Terminal 2.

  1. **Terminal 1:** `Ctrl+C` y levanta la API con el envío apagado:
     ```powershell
     $env:Sending__Enabled = "false"; dotnet run --project Mail.Api --launch-profile http
     ```
     **Esperado:** en el log aparece `Worker de envío desactivado`.
  2. **Terminal 2:**
     ```powershell
     $r11 = Send-Mail @{ to = @("x@ejemplo.com"); subject = "Prueba 11"; body = @{ html = "<p>x</p>" } }
     Start-Sleep 15; Get-Mail $r11.Json.id
     ```
     **Esperado:** `status: Queued` y no te llega nada.
  3. **Terminal 1:** `Ctrl+C`, quita la variable y levanta la API normal:
     ```powershell
     Remove-Item Env:Sending__Enabled
     dotnet run --project Mail.Api --launch-profile http
     ```
  4. **Terminal 2:**
     ```powershell
     Start-Sleep 10; Get-Mail $r11.Json.id
     ```

  **Resultado esperado al final:** `status: Sent` y te llega `[PRUEBA] Prueba 11`.

---

## Lo que no se prueba a mano

- **Destinatario rechazado por el servidor (`PartiallySent`):** en modo prueba todo va a tu correo, que existe, así
  que el servidor nunca rechaza. Lo cubren los tests automáticos (`EmailDispatcherTests`, `MailKitSmtpSenderTests`).
- **Dos instancias de la API a la vez (que no se duplique un envío):** lo cubren los tests automáticos.

## Al terminar

- [ ] **Terminal 1:** confirma con `dotnet user-secrets list --project Mail.Api | Select-String "Smtp:Port"` que el
  puerto es el real. Para la contraseña, basta con que la prueba 9 haya enviado bien.
- [ ] **SQL:** borra los correos de prueba:
  ```sql
  DELETE FROM mail.EmailMessage WHERE SourceApp = N'dev-local';
  ```
- [ ] **Terminal 1:** `Ctrl+C` para apagar la API si ya no la necesitas.
