# Pruebas manuales — ES-5: diseño corporativo, firma y adjuntos de reportes

Este archivo se sigue de arriba abajo, sin saltar a otros. Marca cada casilla al terminar el paso.

## Qué se está probando

1. **Diseño corporativo.** Todo correo sale, por defecto, dentro del mismo diseño que hoy usa `ConfigServices`
   (`bodyMail` de `MailConfig.cs`): barra azul con "LRGT" arriba, el contenido en una caja blanca, la firma con
   "Atentamente," y un pie gris "Este correo es generado automáticamente, por favor no responda directamente.".
   Con `layout: "ninguno"` el correo sale con el HTML tal cual lo mandó la app, sin diseño.
2. **Firma.**
   - Sin `signature` en el pedido → la firma por defecto, que se configura en `Layout:DefaultSignature`
     (hoy "Departamento de Sistemas").
   - `signature: ""` (o un solo carácter, como `"-"`) → sin bloque de firma.
   - Cualquier otro texto → esa firma. Si trae HTML, se muestra como texto (se codifica por seguridad).
3. **Adjuntos de reportes (`renderId`).** Una app puede pedir adjuntar un reporte ya generado por su
   identificador, sin mandar el archivo. El reporte se busca **al enviar**. Mientras no exista el servicio de
   reportes (`csd-reports`), se busca en una carpeta local, con una subcarpeta por app: `{Reports:StubPath}\{app}\{renderId}.pdf`.
   Así una app solo puede adjuntar sus propios reportes.
   - Si el archivo existe → se adjunta.
   - Si no existe → el correo queda `Failed` con `ATTACHMENT_UNAVAILABLE`.
4. **Imagen inline.** Una imagen adjunta con `inline: true` y un `contentId` se muestra dentro del cuerpo
   usando `<img src="cid:...">`, en lugar de aparecer como archivo adjunto.

## Qué vas a usar

| Nombre en este documento | Qué es |
|---|---|
| **Terminal 1** | Una ventana de PowerShell 7 donde corre la API. Se queda abierta mostrando el log. |
| **Terminal 2** | Otra ventana de PowerShell 7, abierta en la raíz del repo, donde escribes los comandos de prueba. |
| **SQL** | SQL Server Management Studio (o Azure Data Studio) conectado a la base **`Test_DataInsight`**. |
| **Tu correo** | La bandeja de la dirección que pusiste en `TestMode:RedirectTo`. Ábrelo en **Outlook** para la prueba 9. |

> ⚠️ Mientras pruebes, `TestMode:RedirectTo` tiene que tener tu correo. Si quedara vacío, la API enviaría a los
> destinatarios reales del pedido.

---

## Preparación

### P1. Limpiar la cola

- [x] **Dónde:** SQL.
  ```sql
  DELETE FROM mail.EmailMessage WHERE SourceApp = N'dev-local' AND Status IN ('Queued', 'Sending');
  ```

### P2. Carpeta de reportes de prueba

- [ ] **Dónde:** Terminal 1, en la raíz del repo, **con la API detenida** (`Ctrl+C` si estaba corriendo).

  Esta carpeta hace de "servicio de reportes" mientras no exista `csd-reports`.

  1. Crea la carpeta. La subcarpeta `dev-local` es el nombre de la app de tu key (`SourceApp`):
     ```powershell
     New-Item -ItemType Directory -Force C:\temp\csd-reports-stub\dev-local
     ```
  2. Copia **cualquier PDF** con el nombre `estado-cuenta-001.pdf`. Por ejemplo, el primero que haya en Descargas:
     ```powershell
     $pdf = Get-ChildItem $HOME\Downloads -Filter *.pdf | Select-Object -First 1
     $pdf.FullName   # si sale vacío, cambia $HOME\Downloads por una carpeta donde tengas un PDF
     Copy-Item $pdf.FullName C:\temp\csd-reports-stub\dev-local\estado-cuenta-001.pdf
     ```
  3. Dile a la API dónde está la carpeta:
     ```powershell
     dotnet user-secrets set Reports:StubPath "C:\temp\csd-reports-stub" --project Mail.Api
     ```

### P3. Levantar la API

- [x] **Dónde:** Terminal 1.
  ```powershell
  dotnet run --project Mail.Api --launch-profile http
  ```
  Espera `Now listening on: http://localhost:5031`. En el log **no** debe aparecer `Worker de envío desactivado`.
  **No cierres esta terminal.**

### P4. Cargar la key y las funciones de ayuda

- [ ] **Dónde:** Terminal 2, en la raíz del repo. Obligatorio antes de cualquier prueba y cada vez que abras una
  Terminal 2 nueva.

  1. Lee la key `dev-local` de tus user-secrets (no se muestra):
     ```powershell
     $base = "http://localhost:5031/v1/emails"
     $key  = [string]((dotnet user-secrets list --project Mail.Api) -match '^Scalar:ApiKey = ' -replace '^Scalar:ApiKey = ','')
     $key.Length
     ```
     Debe mostrar **43**. Si muestra 0: no estás en la raíz del repo o falta el secret `Scalar:ApiKey`.
  2. Crea las funciones (copia el bloque completo):
     ```powershell
     function Send-Mail($body, $idem = [guid]::NewGuid().ToString()) {
       $r = Invoke-WebRequest $base -Method Post -SkipHttpErrorCheck `
         -Headers @{ 'X-Api-Key' = $key; 'Idempotency-Key' = $idem } `
         -ContentType 'application/json' -Body ($body | ConvertTo-Json -Depth 5)
       [pscustomobject]@{ Code = [int]$r.StatusCode; Json = if ($r.Content) { $r.Content | ConvertFrom-Json } }
     }
     function Call-Api($path = "", $method = "Get", [switch]$NoKey) {
       $headers = if ($NoKey) { @{} } else { @{ 'X-Api-Key' = $key } }
       $r = Invoke-WebRequest "$base$path" -Method $method -SkipHttpErrorCheck -Headers $headers
       [pscustomobject]@{ Code = [int]$r.StatusCode; Json = if ($r.Content) { $r.Content | ConvertFrom-Json } }
     }
     function Get-Mail($id) { (Call-Api "/$id").Json | ConvertTo-Json -Depth 5 }
     ```
  3. Comprueba que la key funciona:
     ```powershell
     (Call-Api "?pageSize=1").Code
     ```
     Debe mostrar **200**. Si muestra 401, la key no coincide con la de la base (revisa que `ConnectionStrings:Mail`
     apunte a `Test_DataInsight`).

---

## Pruebas

### 1. Diseño corporativo por defecto

- [x] **Qué comprueba:** que un correo sin `layout` sale con el diseño de la empresa y la firma por defecto.

  **Dónde:** Terminal 2, luego tu correo.

  1. Envía sin `layout` ni `signature`:
     ```powershell
     $r1 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 1"; body = @{ html = "<p>Hola, este es el contenido.</p>" } }
     Start-Sleep 10; Get-Mail $r1.Json.id
     ```

  **Resultado esperado:**
  - En la respuesta: `status: Sent`.
  - En tu correo, de arriba abajo:
    1. barra azul con "LRGT";
    2. caja blanca con el recuadro rojo/amarillo "CORREO DE PRUEBA — ambiente Development" y, debajo, "Hola, este es el contenido.";
    3. línea gris, "Atentamente," y "Departamento de Sistemas" en negrita;
    4. pie gris "Este correo es generado automáticamente, por favor no responda directamente.".
  - Compáralo con un correo que hoy mande `ConfigServices`: debe verse igual (salvo el recuadro de prueba).

  **Si no pasa:** si llega sin diseño, revisa que la API se haya reiniciado después de compilar ES-5.

### 2. Sin diseño (`layout: "ninguno"`)

- [ ] **Qué comprueba:** que una app puede mandar su propio HTML sin que se le agregue el diseño.

  **Dónde:** Terminal 2, luego tu correo.
  ```powershell
  $r2 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 2"; layout = "ninguno"; body = @{ html = "<h2>Mi propio diseño</h2><p>Sin barra azul.</p>" } }
  Start-Sleep 10; Get-Mail $r2.Json.id
  ```

  **Resultado esperado:** `status: Sent`. En tu correo: el recuadro de prueba y luego "Mi propio diseño / Sin barra
  azul.", **sin** barra "LRGT", sin firma y sin pie.

### 3. Firma propia

- [ ] **Qué comprueba:** que la app puede poner su propia firma.

  **Dónde:** Terminal 2, luego tu correo.
  ```powershell
  $r3 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 3"; signature = "Departamento de Ventas"; body = @{ html = "<p>Con firma propia.</p>" } }
  Start-Sleep 10; Get-Mail $r3.Json.id
  ```

  **Resultado esperado:** con diseño; abajo "Atentamente," y "Departamento de Ventas".

### 4. Sin firma

- [x] **Qué comprueba:** que se puede quitar la firma enviando `signature` vacía (o de un carácter, como hacen hoy
  algunas apps).

  **Dónde:** Terminal 2, luego tu correo.
  ```powershell
  Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 4a"; signature = ""; body = @{ html = "<p>Sin firma (vacía).</p>" } } | Out-Null
  Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 4b"; signature = "-"; body = @{ html = "<p>Sin firma (guion).</p>" } } | Out-Null
  ```

  **Resultado esperado:** los dos llegan con diseño (barra "LRGT" y pie), pero **sin** "Atentamente," ni firma.

### 5. Firma con HTML

- [x] **Qué comprueba:** que una firma con etiquetas HTML no altera el correo: se muestra como texto.

  **Dónde:** Terminal 2, luego tu correo.
  ```powershell
  Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 5"; signature = "<b>Ventas</b>"; body = @{ html = "<p>Firma con HTML.</p>" } } | Out-Null
  ```

  **Resultado esperado:** la firma se ve literalmente como `<b>Ventas</b>` (con los signos `<` y `>`), **no** como
  "Ventas" en negrita.

### 6. Firma por defecto configurable

- [x] **Qué comprueba:** que la firma que se usa cuando el pedido no trae una se cambia por configuración, sin tocar código.

  **Dónde:** Terminal 1, Terminal 2 y tu correo.

  1. **Terminal 1:** `Ctrl+C`, cambia la firma por defecto y levanta la API:
     ```powershell
     dotnet user-secrets set Layout:DefaultSignature "Equipo de Tecnología" --project Mail.Api
     dotnet run --project Mail.Api --launch-profile http
     ```
  2. **Terminal 2:**
     ```powershell
     Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 6"; body = @{ html = "<p>Firma por defecto cambiada.</p>" } } | Out-Null
     ```
     **Esperado:** firma "Equipo de Tecnología".
  3. **Restaurar — Terminal 1:** `Ctrl+C`, quita el valor y levanta la API:
     ```powershell
     dotnet user-secrets remove Layout:DefaultSignature --project Mail.Api
     dotnet run --project Mail.Api --launch-profile http
     ```
     Vuelve a usarse "Departamento de Sistemas" (el valor de `appsettings.json`).

### 7. Adjunto de reporte encontrado

- [x] **Qué comprueba:** que un correo con `renderId` adjunta el reporte de la carpeta de prueba.

  **Requisito:** P2 hecho (`C:\temp\csd-reports-stub\dev-local\estado-cuenta-001.pdf` existe).

  **Dónde:** Terminal 2, luego tu correo.
  ```powershell
  $r7 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 7"; body = @{ html = "<p>Adjunto su estado de cuenta.</p>" }; attachments = @(@{ fileName = "EstadoCuenta.pdf"; renderId = "estado-cuenta-001" }) }
  $r7.Code
  Start-Sleep 10; Get-Mail $r7.Json.id
  ```

  **Resultado esperado:**
  - `$r7.Code` = 202 y luego `status: Sent`.
  - En tu correo, adjunto **`EstadoCuenta.pdf`** (el nombre que pidió la app, no `estado-cuenta-001.pdf`); al abrirlo
    es el PDF que copiaste.

### 8. Adjunto de reporte inexistente

- [x] **Qué comprueba:** que si el reporte no existe, el correo no sale incompleto: queda fallido con un código claro.

  **Dónde:** Terminal 2.
  ```powershell
  $r8 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 8"; body = @{ html = "<p>x</p>" }; attachments = @(@{ fileName = "NoExiste.pdf"; renderId = "no-existe-999" }) }
  Start-Sleep 10; Get-Mail $r8.Json.id
  ```

  **Resultado esperado:** `status: Failed`, `attempts: 1`, `lastError.code: ATTACHMENT_UNAVAILABLE`. No te llega nada.

### 9. Imagen inline (logo por CID)

- [x] **Qué comprueba:** que una imagen adjunta como inline se ve **dentro** del cuerpo, no como archivo aparte.

  **Dónde:** Terminal 2, luego tu correo **en Outlook**.

  1. Una imagen PNG pequeña (cuadro azul de 48×48) ya convertida a base64:
     ```powershell
     $png = "iVBORw0KGgoAAAANSUhEUgAAADAAAAAwCAIAAADYYG7QAAAAOElEQVR42u3OMQ0AAAgDsOlGI6LmgnA0qYAms78ICQkJCQkJCQkJCQkJCQkJCQkJCQkJCQkJCd0pIEJ2ph4pZwAAAAAASUVORK5CYII="
     ```
  2. Envía el correo; el cuerpo referencia la imagen con `cid:logo`, el mismo `contentId` del adjunto:
     ```powershell
     $r9 = Send-Mail @{ to = @("cliente@ejemplo.com"); subject = "ES-5 prueba 9"; body = @{ html = "<p>Logo:</p><img src='cid:logo' width='48' height='48' alt='logo'>" }; attachments = @(@{ fileName = "logo.png"; contentType = "image/png"; contentBase64 = $png; inline = $true; contentId = "logo" }) }
     Start-Sleep 10; Get-Mail $r9.Json.id
     ```

  **Resultado esperado:** `status: Sent`. En Outlook, debajo de "Logo:" se ve un **cuadro azul** dentro del cuerpo, y
  no aparece `logo.png` como adjunto en la lista de archivos.

  **Si no pasa:** si Outlook muestra un recuadro con una X, puede estar bloqueando imágenes; pulsa "Descargar
  imágenes" o revisa en Outlook web.

---

## Lo que no se prueba a mano

- **Que una app no pueda adjuntar el reporte de otra:** con la key `dev-local` solo se prueba una app. Lo cubren los
  tests automáticos (`FolderReportFileSourceTests.ReporteDeOtraApp_DevuelveNull`).
- **Servicio de reportes caído (reintento automático):** el stub de carpeta nunca está "caído". Lo cubren los tests
  automáticos (`EmailDispatcherTests.AdjuntoReportOrigenCaido_VuelveAQueued`).

## Al terminar

- [x] **Terminal 1:** confirma que no quedó una firma por defecto de prueba:
  ```powershell
  dotnet user-secrets list --project Mail.Api | Select-String "Layout:"
  ```
  No debe mostrar nada (se usa la de `appsettings.json`).
- [x] **SQL:** borra los correos de prueba:
  ```sql
  DELETE FROM mail.EmailMessage WHERE SourceApp = N'dev-local';
  ```
- [ ] Puedes dejar `Reports:StubPath` y la carpeta para próximas pruebas, o quitarlos:
  `dotnet user-secrets remove Reports:StubPath --project Mail.Api`.
