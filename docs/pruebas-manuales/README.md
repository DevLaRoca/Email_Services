# Pruebas manuales

Checklists para probar a mano cada issue contra la base `Test_DataInsight`. Complementan los tests automáticos
(`dotnet test`): aquí se prueba lo que necesita la API levantada, la base real o el servidor SMTP.

| Issue | Archivo | Qué cubre |
|---|---|---|
| ES-3 | [ES-3.md](ES-3.md) | Encolado `/v1/emails`: validaciones, idempotencia, plantillas, adjuntos, búsqueda, cancelar/reintentar |
| ES-4 | [ES-4.md](ES-4.md) | Worker y envío SMTP: modo prueba, conexión por lote, prioridad, errores, reintentos, huérfanos |
| ES-5 | [ES-5.md](ES-5.md) | Diseño corporativo, firma, layout ninguno, adjuntos de reportes (`renderId`), imagen inline |
| ES-6 | [ES-6.md](ES-6.md) | `/health/ready` (base, SMTP, cola), `/metrics`, reintento con `EMAIL_PURGED` |
| ES-19 | [ES-19.md](ES-19.md) | Adjuntos por `fileId` de File Service (reemplaza `renderId` y `multipart` de ES-3 y ES-5) |
| ES-20 | [ES-20.md](ES-20.md) | Adjuntos base64 se suben a File Service; mail-services sin carpeta de adjuntos (reemplaza C7 de ES-19) |

## Preparación común (una vez por terminal)

Todo se corre en **PowerShell 7** desde la raíz del repo.

1. **User-secrets necesarios** (se cargan una vez; nunca se pegan en chats ni se suben al repo):

   | Clave | Para qué |
   |---|---|
   | `ConnectionStrings:Mail` | apunta a `Test_DataInsight` |
   | `Scalar:ApiKey` | la key `dev-local` en texto plano (la API solo guarda su hash) |
   | `Smtp:Host`, `Smtp:Port`, `Smtp:Security`, `Smtp:User`, `Smtp:Password`, `Smtp:FromAddress` | servidor SMTP (ES-4 en adelante) |
   | `TestMode:RedirectTo` | **tu correo**: todo envío se redirige ahí (ES-4 en adelante) |

   > ⚠️ Con `Smtp:Host` cargado, la API **envía de verdad** los correos `Queued`. Mientras pruebes, deja siempre
   > `TestMode:RedirectTo` con tu correo; si queda vacío, los correos van a los destinatarios reales.

2. **Levantar la API** (terminal 1):
   ```powershell
   dotnet run --project Mail.Api --launch-profile http
   ```
   Queda en `http://localhost:5031`. Scalar (interfaz para probar) en `http://localhost:5031/scalar`.

3. **Cargar la key y las funciones de ayuda** (terminal 2). Toma la key de tus user-secrets sin mostrarla:
   ```powershell
   $base = "http://localhost:5031/v1/emails"
   $key  = [string]((dotnet user-secrets list --project Mail.Api) -match '^Scalar:ApiKey = ' -replace '^Scalar:ApiKey = ','')
   $key.Length   # debe dar 43; si da 0, estás fuera de la raíz del repo o falta el secret

   # Envía un correo. Devuelve el código HTTP y el JSON de respuesta.
   function Send-Mail($body, $idem = [guid]::NewGuid().ToString()) {
     $r = Invoke-WebRequest $base -Method Post -SkipHttpErrorCheck `
       -Headers @{ 'X-Api-Key' = $key; 'Idempotency-Key' = $idem } `
       -ContentType 'application/json' -Body ($body | ConvertTo-Json -Depth 5)
     [pscustomobject]@{ Code = [int]$r.StatusCode; Json = if ($r.Content) { $r.Content | ConvertFrom-Json } }
   }

   # GET / POST genérico sobre /v1/emails (ruta relativa: "", "/{id}", "/{id}/cancel", "?status=Queued"...).
   function Call-Api($path = "", $method = "Get", [switch]$NoKey) {
     $headers = if ($NoKey) { @{} } else { @{ 'X-Api-Key' = $key } }
     $r = Invoke-WebRequest "$base$path" -Method $method -SkipHttpErrorCheck -Headers $headers
     [pscustomobject]@{ Code = [int]$r.StatusCode; Json = if ($r.Content) { $r.Content | ConvertFrom-Json } }
   }

   # Atajo para ver el estado de un correo.
   function Get-Mail($id) { (Call-Api "/$id").Json | ConvertTo-Json -Depth 5 }
   ```

4. **Si algo falla**, anota el código de error (`code`) y el `correlationId` de la respuesta: con eso se busca en los logs.
