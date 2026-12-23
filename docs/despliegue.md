# Despliegue y operación de `mail-services`

Procedimiento para publicar el servicio. Hoy solo se publica en **pruebas** (`WAP-LR2`); Producción queda para
después (punto 6). Los valores entre `<…>` se reemplazan por los del entorno.

**Cómo se aloja:** en **IIS**, con un sitio `mail-services` y un pool `mail-services` en el puerto `5080`.

- **Una vez por servidor, a mano** (punto 1): el sitio, el pool, sus variables de entorno, permisos, base y red, con el
  **Administrador de IIS** y el **Explorador de archivos**. PowerShell solo donde no hay pantalla (cifrar secretos,
  reiniciar IIS después del Hosting Bundle y la identidad gMSA del pool).
- **Cada versión, automático** (punto 2): un merge en `qa` corre el pipeline, y el agente `WAP-LR2` deja la versión
  en `D:\mail-services\releases\<versión>` y apunta el sitio a esa carpeta. Volver atrás es apuntarlo a la anterior.

> La forma anterior (servicio de Windows con `deploy.ps1`, `install-service.ps1` y `rollback.ps1`) queda en el
> [anexo A](#anexo-a-servicio-de-windows-con-scripts). No se usan las dos a la vez en el mismo servidor: las dos
> escuchan en el puerto `5080`.

## 1. Preparar el servidor (una vez por servidor)

Todo como administrador del servidor.

### 1.1 ASP.NET Core Hosting Bundle

1. Descargar el **ASP.NET Core Runtime 10.0 – Windows Hosting Bundle** desde la página de descargas de .NET 10
   (dotnet.microsoft.com → Download .NET 10 → *ASP.NET Core Runtime* → *Hosting Bundle*).
2. Ejecutar el instalador → **Instalar** → **Cerrar**.
3. Reiniciar IIS para que cargue el módulo (no tiene botón equivalente que cubra todo; en PowerShell como administrador):
   ```powershell
   iisreset
   ```
   **Esperado:** `Internet services successfully restarted`.

**Verificar:** Administrador de IIS → nombre del servidor → **Módulos** → en la lista aparece `AspNetCoreModuleV2`.

### 1.2 Carpetas

Explorador de archivos → `D:\` → **Nuevo → Carpeta** `mail-services`. Dentro, crear dos carpetas:

| Carpeta | Para qué |
|---|---|
| `D:\mail-services\releases` | una subcarpeta por versión (`1.3.0-b123`, …) |
| `D:\mail-services\logs` | logs de la API |

No hay carpeta de configuración: toda la configuración va en las variables de entorno del pool (punto 1.8).

### 1.3 Cuenta del pool: elegir con qué usuario corre la API

**Por qué importa.** El pool de IIS ejecuta la API con un usuario de Windows: su *identidad*. La API **no** tiene
usuario y contraseña de SQL. La cadena de conexión usa `Integrated Security=True`, así que SQL Server deja entrar a
quien sea esa identidad. Esa misma identidad es la que necesita permiso en las carpetas (punto 1.5). En este paso no
se configura nada: solo se **decide** qué identidad usar y se anotan los nombres, que se usan en 1.4, 1.5 y 1.6.

| Opción | Qué es | A favor | En contra |
|---|---|---|---|
| **A. gMSA** (recomendada) | Una cuenta de dominio de servicio que crea **infraestructura**, por ejemplo `DOMINIO\svc-mail-services$`. Windows le cambia la contraseña solo | Nadie conoce ni vence su contraseña; es solo de mail-services | Hay que pedirla y esperar a que la creen y la habiliten en `WAP-LR2` |
| **B. Cuenta de dominio normal** | Un usuario de dominio con contraseña, por ejemplo `DOMINIO\svc-mail-services` | Se crea rápido | Si la contraseña vence o la cambian, el pool se detiene y hay que actualizarla en IIS |
| **C. Identidad del pool** (la que IIS trae por defecto) | IIS crea el usuario `IIS AppPool\mail-services`. Hacia SQL Server en otra máquina sale como **la cuenta del equipo**, `DOMINIO\WAP-LR2$` | No hay que pedir nada | En SQL, el permiso queda para **todo** lo que corra en `WAP-LR2` con identidad de pool, no solo para mail-services |

**Qué hacer:**
1. Pregunta a infraestructura si te pueden dar una gMSA para mail-services en `WAP-LR2` (opción A). Si en pruebas no
   quieres esperar, usa la C, y en Producción pide la A.
2. Anota los nombres que corresponden a tu opción:

| Dónde se usa | A. gMSA | B. Cuenta normal | C. Identidad del pool |
|---|---|---|---|
| 1.4 Identidad del pool | `DOMINIO\svc-mail-services$` (por PowerShell, ver 1.4) | `DOMINIO\svc-mail-services` + contraseña | dejar **ApplicationPoolIdentity** (no se cambia) |
| 1.5 Permisos de carpetas | `DOMINIO\svc-mail-services$` | `DOMINIO\svc-mail-services` | `IIS AppPool\mail-services`, escrito así. En **Ubicaciones…** elige el equipo local, no el dominio |
| 1.6 Login de SQL Server | `DOMINIO\svc-mail-services$` | `DOMINIO\svc-mail-services` | `DOMINIO\WAP-LR2$` (cuenta del equipo) |

> Con la opción C, si SQL Server está en el **mismo** servidor que IIS, el login es `IIS AppPool\mail-services` en lugar de
> `DOMINIO\WAP-LR2$`.

### 1.4 Pool de aplicaciones

Administrador de IIS → nombre del servidor → **Grupos de aplicaciones** → **Agregar grupo de aplicaciones…**:

| Campo | Valor |
|---|---|
| Nombre | `mail-services` |
| Versión de .NET CLR | **Sin código administrado** |
| Modo de canalización administrada | Integrada |
| Iniciar el grupo de aplicaciones inmediatamente | marcado |

Luego, sobre `mail-services` → **Configuración avanzada…**:

| Sección | Opción | Valor | Por qué |
|---|---|---|---|
| General | **Modo de inicio** (Start Mode) | `AlwaysRunning` | el worker que envía los correos corre de fondo: el pool debe arrancar con IIS, sin esperar una petición |
| Modelo de proceso | **Identidad** | según 1.3: A y B → *Cuenta personalizada*; C → dejar `ApplicationPoolIdentity` | la identidad elegida en 1.3 |
| Modelo de proceso | **Tiempo de espera de inactividad (minutos)** | `0` | si no, IIS apaga el pool sin peticiones y los correos dejan de salir |
| Modelo de proceso | **Cargar perfil de usuario** | `True` | la API descarga adjuntos a `%TEMP%` de la cuenta |
| Reciclaje | **Intervalo de tiempo regular (minutos)** | `0` | sin reciclajes programados a mitad de un envío |
| Reciclaje | **Deshabilitar reciclaje superpuesto** | `True` | un solo proceso a la vez |

**Con una gMSA**, la ventana de identidad pide contraseña y no se puede dejar vacía. En ese caso, en PowerShell como
administrador:
```powershell
Import-Module WebAdministration
Set-ItemProperty IIS:\AppPools\mail-services -Name processModel -Value @{ identityType = 3; userName = 'DOMINIO\svc-mail-services$'; password = '' }
(Get-ItemProperty IIS:\AppPools\mail-services -Name processModel).userName
```
**Esperado:** la última línea muestra `DOMINIO\svc-mail-services$`.

### 1.5 Permisos de las carpetas

Explorador de archivos → clic derecho en la carpeta → **Propiedades → Seguridad → Editar… → Agregar…** → escribir la
cuenta del pool → **Comprobar nombres** → **Aceptar**, y marcar:

| Carpeta | Permiso para la cuenta del pool |
|---|---|
| `D:\mail-services` | **Lectura y ejecución** (se hereda a `releases`) |
| `D:\mail-services\logs` | **Modificar** |

Con la opción C de 1.3, el nombre a agregar es `IIS AppPool\<nombre del pool>`. En **Ubicaciones…** hay que elegir el
equipo, no el dominio.

Ninguna carpeta guarda secretos: van en el pool (punto 1.8).

### 1.6 Base de datos

En SSMS, conectado al SQL Server del entorno, con el **nombre de login** que anotaste en 1.3:

1. **Seguridad → Inicios de sesión** → clic derecho → **Nuevo inicio de sesión…**
   - **Nombre de inicio de sesión:** el de 1.3 (por ejemplo `DOMINIO\svc-mail-services$` o `DOMINIO\WAP-LR2$`).
   - **Autenticación de Windows**.
   - Página **Asignación de usuarios**: marcar `DataInsight`. En **Esquema predeterminado** escribir `mail`. No
     marcar ningún rol.
   - **Aceptar**.
2. Darle permiso **solo** sobre el esquema `mail`. Nueva consulta, conectada a `DataInsight`, con el mismo nombre:
   ```sql
   GRANT SELECT, INSERT, UPDATE, DELETE ON SCHEMA::[mail] TO [DOMINIO\svc-mail-services$];
   ```
   Es lo mismo que hace `database/mail/003_usuario_servicio.sql`, pero con el nombre ya puesto. La API no ve ni toca
   las tablas `dbo` de `DataInsight`.
3. Correr los scripts de `database/mail/` que falten, en orden: `001` a `004` la primera vez; `005`, `006` y `007`
   según la versión (ver punto 2.1, "Antes del merge"). Todos se pueden correr más de una vez.

**Verificar:**
```sql
SELECT name, default_schema_name FROM sys.database_principals WHERE name = N'DOMINIO\svc-mail-services$';
```
**Esperado:** una fila, con `default_schema_name = mail`.

### 1.7 Red

- **Entrada al puerto 5080:** *Windows Defender Firewall con seguridad avanzada* → **Reglas de entrada → Nueva
  regla…** → **Puerto** → TCP `5080` → **Permitir la conexión** → perfil **Dominio** → nombre `mail-services 5080`. Luego,
  en sus **Propiedades → Ámbito → Direcciones IP remotas**, agregar solo la red interna.
  El servicio va en HTTP sin TLS: nunca se publica a internet. La API key y el contenido de los correos viajan sin
  cifrar dentro de la red interna.
- **Salida a File Service:** si el servidor no está en la subred de `ADFS-SERVER`, hay que agregar su IP a la regla
  `file-services 5090` de `ADFS-SERVER`. Comprobación, en este servidor:
  ```powershell
  curl.exe -s -o NUL -w "%{http_code}" http://ADFS-SERVER:5090/health/ready
  ```
  **Esperado:** `200`. Con `000` no hay conexión.
- **DNS:** un nombre interno apuntando al servidor.

### 1.8 Configuración: todo en variables de entorno del pool

**Toda** la configuración de la API va en las **variables de entorno del pool** de IIS. No hay
`appsettings.Production.json` ni nada que copiar en cada versión:

- Se carga una vez y sigue igual al cambiar de versión, porque vive en el pool y no en la carpeta del sitio.
- La API trae en su paquete `appsettings.json` con los valores por defecto (límites, reintentos, retención). Las
  variables del pool solo dicen lo propio del servidor y ganan sobre esos valores.

**Cómo se escribe el nombre.** Cada `:` de la clave se escribe `__` (dos guiones bajos). Las listas llevan el número de
posición, empezando en `0`:

| Clave | Variable de entorno |
|---|---|
| `ConnectionStrings:Mail` | `ConnectionStrings__Mail` |
| `FileService:ApiKey` | `FileService__ApiKey` |
| `Monitoring:AllowedNetworks` (lista) | `Monitoring__AllowedNetworks__0`, `Monitoring__AllowedNetworks__1`, … |

**1. Cifrar los secretos** (contraseña SMTP, key de File Service y key de Seq si la pide). Se cifran **en este mismo
servidor**. No hay pantalla para esto. En **Windows PowerShell** (no hace falta administrador), pegar el bloque,
escribir el secreto cuando lo pida y copiar la línea `dpapi:…` que imprime. Repetir por cada secreto:
```powershell
Add-Type -AssemblyName System.Security
$secreto = Read-Host 'Texto a cifrar' -AsSecureString
$texto = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secreto))
$cifrado = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($texto), [Text.Encoding]::UTF8.GetBytes('csd-mail'), 'LocalMachine')
'dpapi:' + [Convert]::ToBase64String($cifrado)
Remove-Variable secreto, texto
```
**Esperado:** una línea que empieza con `dpapi:`.
- La API descifra al arrancar cualquier valor que empiece con `dpapi:`.
- El cifrado es DPAPI `LocalMachine`: solo se descifra en esta máquina. En otro servidor hay que generarlo de nuevo.

**2. Cargar las variables en el pool** (después de crear el pool, punto 1.4):
1. Administrador de IIS → nombre del **servidor** (arriba en el árbol, no el sitio) → **Editor de configuración**
   (*Configuration Editor*, en la sección *Administración*).
2. **Sección:** `system.applicationHost/applicationPools` → clic en la fila **(Colección)** → botón **`…`** a la derecha.
3. En la lista, seleccionar el pool `mail-services`. Abajo, en sus propiedades, clic en **environmentVariables** → botón
   **`…`**.
4. **Agregar** una fila por variable (`name` y `value`):

   | name | value | Notas |
   |---|---|---|
   | `ConnectionStrings__Mail` | `Server=<instancia>;Database=DataInsight;Integrated Security=True;TrustServerCertificate=True;Application Name=mail-services` | sin usuario ni contraseña: entra la identidad del pool (1.3) |
   | `Smtp__Host` | `<host SMTP>` | |
   | `Smtp__Port` | `587` | |
   | `Smtp__User` | `<usuario SMTP>` | |
   | `Smtp__Password` | `dpapi:…` | **secreto**, cifrado en el paso 1 |
   | `Smtp__FromAddress` | `<remitente>` | |
   | `Smtp__FromName` | `<nombre del remitente>` | |
   | `FileService__BaseUrl` | `http://<host de File Service>:5090` | `http://localhost:5090` si File Service corre en este servidor |
   | `FileService__ApiKey` | `dpapi:…` | **secreto**: key de `mail-service` con `files:read`, `files:write` y `files:check-access` (FS-42 paso 7) |
   | `Logging__File__Path` | `D:\mail-services\logs\mail-services-.log` | la API agrega la fecha al nombre |
   | `TestMode__RedirectTo` | `<buzón de pruebas>` | **solo en pruebas**: todos los correos llegan ahí. En Producción, no crear la variable |
   | `Monitoring__AllowedNetworks__0` | `<IP de Prometheus>` | una variable por IP (`__1`, `__2`…). Sin variables, solo el propio servidor ve `/health/ready` y `/metrics` |
   | `Seq__ServerUrl` | `<url de Seq>` | |
   | `Seq__ApiKey` | `dpapi:…` | **secreto**, solo si Seq pide key |

5. Cerrar las ventanas y, en el panel derecho del Editor de configuración, **Aplicar**.
6. **Grupos de aplicaciones** → `mail-services` → **Reciclar…**, para que el proceso tome las variables. Cada vez que se
   cambie una variable hay que reciclar.

**No va:** la sección `Kestrel`. En IIS el puerto lo pone el enlace del sitio (punto 1.9).

**Verificar los nombres** (PowerShell como administrador; muestra solo los nombres, no los valores):
```powershell
Import-Module WebAdministration
(Get-ItemProperty IIS:\AppPools\mail-services -Name environmentVariables).Collection | ForEach-Object name
```
**Esperado:** las variables de la tabla, escritas igual. Un nombre mal escrito (por ejemplo `Smtp_Password` con un
solo guion bajo) la API lo ignora sin avisar. Después de publicar (punto 4), `/health/ready` debe mostrar `smtp` y
`fileservice` en `Healthy`. Si falta una variable obligatoria, en Production la API no arranca y el Visor de eventos
dice cuál (por ejemplo `FileService:ApiKey es obligatoria en Production`).

> Las variables quedan en `C:\Windows\System32\inetsrv\config\applicationHost.config`, que solo leen
> Administradores y SYSTEM. Los secretos van cifrados (`dpapi:`): ni un administrador que abra ese archivo los ve en
> claro. IIS guarda copias de ese archivo en `C:\inetpub\history`, así que un cambio mal hecho se puede recuperar.

### 1.9 Sitio web

Se crea una vez, apuntando a una carpeta vacía. El pipeline lo apunta después a cada versión (punto 2).

1. Explorador de archivos → crear `D:\mail-services\releases\inicial` (vacía).
2. Administrador de IIS → **Sitios** → **Agregar sitio web…**:

   | Campo | Valor |
   |---|---|
   | Nombre del sitio | `mail-services` |
   | Grupo de aplicaciones | **Seleccionar…** → `mail-services` |
   | Ruta de acceso física | `D:\mail-services\releases\inicial` |
   | Enlace | Tipo `http`, Dirección IP **Todas las no asignadas**, Puerto `5080`, Nombre de host **vacío**. Con una IP fija o un nombre de host, IIS responde `400 Invalid Hostname` a `localhost` y las pruebas del punto 4 no funcionan tal cual |
   | Iniciar sitio web inmediatamente | marcado |

3. Sobre el sitio `mail-services` → **Administrar sitio web → Configuración avanzada…** → **Precarga habilitada** =
   `True`. Junto con `AlwaysRunning` del pool, la API arranca con IIS sin esperar la primera petición.

Hasta la primera publicación, el sitio responde `403` o `404`: es normal, la carpeta está vacía.

> El ambiente es **Production** por defecto en IIS: no hace falta definir `ASPNETCORE_ENVIRONMENT`.

### 1.10 Agente de despliegue (`WAP-LR2`)

El que publica es el agente de Azure DevOps instalado en el servidor (pool `modulos-datainsight`, agente `WAP-LR2`):

- Su cuenta debe ser **administrador local**: el script cambia la ruta del sitio y reinicia el pool.
- No necesita permisos en SQL ni conoce secretos. La configuración ya está en el pool (punto 1.8) y el script no la
  toca.
- En Azure DevOps: **Pipelines → Environments → New environment** `mail-services-pruebas` (tipo *None*). Ahí se
  pueden poner aprobaciones (*Approvals and checks*) si no quieres que cada merge publique sin preguntar.

Los nombres del sitio, del pool y de la carpeta son parámetros del pipeline (`iisSite`, `iisAppPool`, `deployRoot`,
por defecto `mail-services` y `D:\mail-services`). Si en el servidor usas otros, cambia los valores por defecto en
`azure-pipelines.yml`.

## 2. Publicar una versión

### 2.1 Automático: PR y merge en `qa`

| Evento | Qué corre |
|---|---|
| Push a `develop` | nada |
| Se crea o actualiza un **PR** hacia `qa` o `main` | solo **Build**: compila y corre las pruebas. No publica. El resultado aparece como *check* en el PR de GitHub |
| **Merge** en `qa` | **Build** y **Pruebas**: publica en `WAP-LR2` |
| **Run pipeline** a mano | **Build** en cualquier rama; **Pruebas** solo si la rama es `qa` |

Cada merge en `qa` corre el pipeline completo:

1. **Build** (agente `CTOSCANO-LAP`): compila, corre las pruebas y deja el artefacto
   `mail-services` con `package\mail-services-<versión>.zip` y `scripts\`. La versión es
   `<VersionPrefix>-b<BuildId>`, por ejemplo `1.3.0-b123`.
2. **Pruebas** (agente `WAP-LR2`): descarga el artefacto y corre `deploy\deploy-iis.ps1`, que:
   1. descomprime el `.zip` en `D:\mail-services\releases\<versión>` y comprueba que trae `web.config`;
   2. anota la carpeta actual del sitio en `releases\previous.txt`;
   3. apunta el sitio `mail-services` a la carpeta nueva y reinicia el pool;
   4. espera hasta 90 s a que `/health/live` responda `200`, probando contra el enlace real del sitio (IP, puerto y nombre de host). **Si no responde, vuelve solo a la versión anterior** y
      la etapa queda en rojo;
   5. borra las versiones viejas: conserva las últimas 5, y nunca la actual ni la anterior.

Al cambiar de versión, las peticiones de ese momento pueden recibir un `503` breve. Los correos de la cola no se
pierden: siguen en SQL y el worker nuevo los toma.

**Antes del merge**, si la versión lo pide:

| Versión | Qué hacer antes | Detalle |
|---|---|---|
| 1.2.0 | correr `database/mail/006_adjuntos_file_service.sql` | adjuntos por `fileId` |
| 1.3.0 | correr `database/mail/007_adjuntos_solo_file_service.sql` | cancela los correos pendientes con adjunto en disco y borra esas filas |
| 1.3.0 | en las variables del pool (punto 1.8), borrar `Attachments__Path` y `Retention__OrphanMinAgeHours` si existen, y reciclar | ya no se usan |

Los scripts se pueden correr más de una vez.

**Publicar de nuevo sin cambios:** Azure DevOps → Pipelines → el pipeline → **Run pipeline** → rama `qa` → **Run**. Otra
rama solo compila: lo que se publica en pruebas es siempre lo que está en `qa`.

### 2.2 A mano (si el pipeline no está disponible)

1. Conseguir el `.zip`: el artefacto de una ejecución de *Build*, o en el equipo de desarrollo (requiere Node.js 22 o
   superior):
   ```powershell
   dotnet publish Mail.Api/Mail.Api.csproj -c Release -r win-x64 --self-contained true -o publish\app
   cd docs-site; npm ci; npm run build; cd ..
   Copy-Item -Recurse docs-site\dist publish\app\docs-site
   Compress-Archive -Path publish\app\* -DestinationPath mail-services-<versión>.zip
   ```
2. En el servidor, Explorador de archivos: crear `D:\mail-services\releases\<versión>`. Clic derecho en el `.zip` →
   **Extraer todo…** hacia esa carpeta. Comprobar que están `Mail.Api.exe` y `web.config`.
3. Administrador de IIS → **Sitios → `mail-services` → Configuración básica…**. Anotar la **Ruta de acceso física**
   actual, para volver atrás, y cambiarla a `D:\mail-services\releases\<versión>` → **Aceptar**.
4. **Grupos de aplicaciones** → `mail-services` → **Reciclar…**.

## 3. Volver atrás

Administrador de IIS → **Sitios → `mail-services` → Configuración básica…** → **Ruta de acceso física** = la carpeta
de la versión anterior → **Aceptar** → **Grupos de aplicaciones** → `mail-services` → **Reciclar…**.

- **Cuál es la anterior:** la que dice `D:\mail-services\releases\previous.txt` (la escribe cada publicación).
- **Cuándo:** si la versión nueva no arranca, el pipeline ya volvió solo. Esto es para cuando arrancó pero
  `/health/ready` o los correos fallan y no se resuelve rápido.
- **El próximo merge vuelve a publicar:** si el problema está en `qa`, corregirlo o revertir el commit antes del
  siguiente merge.
- **Cuidado con la base:** si la versión nueva corrió un script, la anterior puede necesitar que se revierta. Volver de
  1.3.0 a 1.2.0 requiere el `Down()` de la migración `FileServiceOnlyAttachments`, que no recupera las filas borradas,
  y volver a crear la variable `Attachments__Path` en el pool.

## 4. Verificar después de publicar

En el servidor (PowerShell; `jq` es opcional, solo ordena el JSON):

```powershell
curl.exe -s -o NUL -w "%{http_code}`n" http://localhost:5080/health/live
curl.exe -s http://localhost:5080/health/ready | jq
```
Si responde `400 Invalid Hostname`, el enlace del sitio no es el del punto 1.9: tiene una IP fija (por ejemplo
`192.168.2.18`) o un nombre de host, y IIS solo atiende lo que llega a esa IP o con ese nombre. Lo recomendado es volver
a *Todas las no asignadas* y sin nombre de host (Administrador de IIS → sitio → **Enlaces…** → **Modificar…**): los
demás equipos siguen entrando por la IP o el nombre del servidor. Si se deja la IP fija, las pruebas van a esa IP, y
`/health/ready` y `/metrics` dan `404` hasta agregar esa IP en `Monitoring__AllowedNetworks__N`, porque solo responden al
loopback y a esas redes.
**Esperado:**
- La primera da `200`.
- La segunda: `"status": "Healthy"` y la versión publicada. En `checks` aparecen `database`, `smtp`, `queue` y
  `fileservice`, y desde 1.3.0 **no** aparece `storage`. `fileservice` en `Degraded` no hace caer el servicio, pero hay
  que revisarlo (red o key).

Después:
1. Desde una IP **no** incluida en `Monitoring:AllowedNetworks`, `/health/ready` debe dar `404`.
2. `/metrics` desde Prometheus (o el servidor): aparecen `mail_enqueued_total`, `mail_queue_pending`, etc.
3. Enviar un correo de prueba, con y sin adjunto, y confirmar que llega a `TestMode:RedirectTo` (comandos abajo, en
   *Correo de prueba*).
4. Revisar Seq y `D:\mail-services\logs`: sin errores desde el arranque.
5. `http://<servidor>:5080/docs/` responde `404`: por ahora el pipeline no publica la documentación técnica.

**Correo de prueba.** En PowerShell (sirve Windows PowerShell 5.1 del servidor o PowerShell 7), en el servidor o en
otro equipo de la red.

1. Preparar la sesión. Pega la API key de prueba (la que diste de alta en `mail.ApiClient`) con **clic derecho**, no con
   Ctrl+V:
   ```powershell
   $urlMail  = 'http://localhost:5080'   # desde otro equipo: 'http://192.168.2.18:5080'
   $keyEnvio = Read-Host 'API key de prueba'

   function Send-Mail($adjuntos) {
     $cuerpo = @{ to = @('prueba@example.com'); subject = 'Prueba de publicacion mail-services'; body = @{ html = '<p>Prueba de publicacion</p>' } }
     if ($adjuntos) { $cuerpo.attachments = @($adjuntos) }
     $json = $cuerpo | ConvertTo-Json -Depth 5
     $headers = @{ 'X-Api-Key' = $keyEnvio; 'Idempotency-Key' = [guid]::NewGuid().ToString() }
     try {
       $r = Invoke-WebRequest "$urlMail/v1/emails" -Method Post -UseBasicParsing -ContentType 'application/json; charset=utf-8' -Body ([Text.Encoding]::UTF8.GetBytes($json)) -Headers $headers
       Write-Host "HTTP $([int]$r.StatusCode)"; [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
     } catch {
       # Sirve en Windows PowerShell 5.1 y en PowerShell 7: el cuerpo del error viene en ErrorDetails.
       if ($_.Exception.Response) { Write-Host "HTTP $([int]$_.Exception.Response.StatusCode)" }
       $resp = $_.Exception.Response
       if ($_.ErrorDetails.Message) { $_.ErrorDetails.Message }
       elseif ($resp -and $resp.PSObject.Methods['GetResponseStream']) { (New-Object IO.StreamReader($resp.GetResponseStream())).ReadToEnd() }
       else { $_.Exception.Message }
     }
   }

   function Get-Mail($id) {
     $r = Invoke-WebRequest "$urlMail/v1/emails/$id" -UseBasicParsing -Headers @{ 'X-Api-Key' = $keyEnvio }
     [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
   }
   ```
   **Esperado:** no imprime nada. Cada comando de abajo termina en `| jq`, que ordena el JSON. Si sale
   `jq: command not found`, instalarlo con `winget install jqlang.jq` y abrir otra ventana (o quitar el `| jq`).

2. Sin adjunto:
   ```powershell
   Send-Mail | jq
   ```
   **Esperado:** `HTTP 202` y un JSON con `"id"`. El destinatario `prueba@example.com` no recibe nada: con
   `TestMode__RedirectTo`, todos los correos van a ese buzón.

3. Con adjunto en base64 (una imagen PNG real de 1×1 píxel, no hace falta ningún archivo):
   ```powershell
   Send-Mail @{ fileName = 'pixel.png'; contentBase64 = 'iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==' } | jq
   ```
   **Esperado:** `HTTP 202`. Si sale `503` con `"code": "FILE_SERVICE_UNAVAILABLE"`, revisar `fileservice` en
   `/health/ready` (red o key).

4. Confirmar el envío. Copia el `"id"` de cada respuesta y, después de unos segundos:
   ```powershell
   Get-Mail '<id>' | jq
   ```
   **Esperado:** `"status": "Sent"`. Y en el buzón de `TestMode__RedirectTo` llegan los dos correos, el segundo con
   `pixel.png` adjunto.
   - `"status": "Queued"`: el worker todavía no lo toma; esperar.
   - `"status": "Failed"` o `"Retrying"`: el campo de error dice por qué (SMTP o File Service).

| Respuesta | Causa |
|---|---|
| `HTTP 401` | API key de prueba incorrecta o no dada de alta en `mail.ApiClient` |
| `HTTP 400 Invalid Hostname` (HTML) | la URL no coincide con el enlace del sitio (ver arriba) |
| `HTTP 503` | SMTP o File Service caídos: ver `/health/ready` |

**Si no arranca** (el navegador muestra `HTTP Error 500.30`, `500.31`, `502.5` o `503`):
1. **Visor de eventos → Registros de Windows → Aplicación** → eventos de origen `IIS AspNetCore Module V2`. Ahí está
   el error de arranque, por ejemplo una configuración que falta o la base inaccesible.
2. Si no alcanza: en `D:\mail-services\releases\<versión>\web.config`, con el Bloc de notas, cambiar
   `stdoutLogEnabled="false"` por `"true"` y `stdoutLogFile` por `"D:\mail-services\logs\stdout"`. Guardar, abrir la URL de
   nuevo y leer el archivo `stdout_*.log` en `D:\mail-services\logs`. **Volver a `false` al terminar**: ese log no rota.
3. `503` sin nada en el visor: el pool está detenido. Administrador de IIS → **Grupos de aplicaciones** → `mail-services`
   → **Iniciar**. Si se vuelve a detener, la identidad o su contraseña son incorrectas (punto 1.4).

## 5. Monitoreo

- Prometheus: usar `deploy/prometheus-scrape.example.yml` (job `mail-services`, HTTP al puerto `5080`, cada 30 s). Poner la IP de Prometheus en `Monitoring:AllowedNetworks` (si corre en el mismo servidor, el loopback ya está permitido). Con la lista vacía, fuera de Development, `/metrics` y `/health/ready` solo responden desde el propio servidor. El filtro usa la IP de la conexión: la API va expuesta directo (IIS o Kestrel), sin proxy inverso delante (un proxy haría que todo llegue como loopback; se resuelve en ES-17).
- Grafana: importar `deploy/grafana/mail-services-dashboard.json` y elegir el datasource de Prometheus.
- **Alertas de Grafana** con punto de contacto Teams (no se usa Uptime Kuma):
  - Servicio caído o `/metrics` inaccesible: `up{job="mail-services"} == 0` durante 2 minutos.
  - Cola atascada: `mail_queue_oldest_seconds > 900`.
  - SMTP fallando: `sum(increase(mail_failed_total[15m])) / clamp_min(sum(increase(mail_sent_total[15m])) + sum(increase(mail_failed_total[15m])), 1) > 0.1`.

## 6. Producción (pendiente)

Servidor `WAP-LR1` (mismo pool `modulos-datainsight`). Para habilitarla:
1. Preparar el servidor con el punto 1 (los secretos DPAPI se generan en ese servidor).
2. Agregar al pipeline una etapa `Produccion` con `dependsOn: Pruebas`, un job `deployment` con `environment: mail-services-produccion` (con aprobación en Azure DevOps) y `pool` con `demands: Agent.Name -equals WAP-LR1`, igual que la etapa `Pruebas`.
3. Crear la instancia de Grafana y Prometheus de Producción (hoy no existe; issue ES-16).

Infraestructura como código, blue-green y vueltas atrás automáticas quedan para ES-17. La etapa de despliegue publica en IIS con `deploy\\deploy-iis.ps1` (punto 2.1); Producción tendría el mismo sitio y pool preparados a mano (punto 1).

## 7. Primera publicación

Antes de dar el servicio por instalado: hacer en pruebas una publicación y una vuelta atrás completas, y anotar la fecha en el historial de `docs/servicio-correo.md` §12.

| Fecha | Entorno | Versión | Notas |
|---|---|---|---|
| | | | |

## 8. Varias instancias

El código ya soporta 2 o más nodos detrás de un balanceador interno; con un solo nodo todo funciona igual. Para activarlo:
1. Correr `database/mail/005_indice_intentos.sql` en `DataInsight` (lo corre el desarrollador): crea el índice que usa el límite global de envío.
2. Sin carpeta compartida: mail-services ya no guarda archivos (los adjuntos van a File Service).
3. El mismo `Sending:MaxPerMinute` en todos los nodos: el límite es global (se cuenta en SQL), no se suma por nodo.
4. `ReverseProxy:KnownProxies` (o `KnownNetworks`) con la IP del balanceador, para que la restricción por IP, el rate limit y los logs vean la IP real del cliente. `RateLimit:PerIpPerMinute` sigue siendo por instancia.
5. El balanceador chequea `/health/live`, no `/health/ready`: un SMTP caído no debe sacar nodos, la API sigue encolando.
6. Prometheus raspa **cada nodo** directo (no por el balanceador) y su IP va en `Monitoring:AllowedNetworks` de cada nodo. Los paneles de cola del dashboard usan `max` porque cada instancia reporta la misma cola.
7. La retención corre en una sola instancia a la vez (candado en SQL); las demás saltan la corrida.
8. Si hay un proxy inverso en el mismo servidor, su IP (loopback) debe ir en `ReverseProxy:KnownProxies`; si no, todo lo que reenvíe llega como loopback y pasa la restricción de `/metrics` y `/health/ready`.
9. El firewall del puerto `5080` se abre solo a la red interna (el servicio va en HTTP sin TLS, las API keys viajan en claro) y `appsettings.Production.json` debe tener ACL restringida a administradores y la cuenta del servicio (los valores `dpapi:` los descifra cualquier proceso local).

## Anexo A: servicio de Windows con scripts

Forma anterior: la API corre como **servicio de Windows** con Kestrel en el puerto `5080` (sección `"Kestrel"` de la
configuración), y se publica con los scripts de `deploy/`. Se conserva como alternativa manual: el pipeline
ya no la usa (publica en IIS con `deploy-iis.ps1`). No usarla en un servidor que ya tiene el sitio de IIS: las dos ocupan el puerto `5080`.

### A.1 Preparar el servidor

1. **Carpetas** (como administrador):
   ```powershell
   'releases','config','logs' | ForEach-Object { New-Item -ItemType Directory -Force -Path "D:\mail-services\$_" }
   ```
2. **Cuenta de servicio**: una gMSA (`DOMINIO\svc-mail-services$`, sin contraseña) o una cuenta normal.
3. **Permisos** de la cuenta del servicio: escritura en `logs`; lectura en el resto; `config` solo para la cuenta del servicio y los administradores (ahí viven los secretos cifrados).
   ```powershell
   icacls D:\mail-services\logs /grant "<cuenta>:(OI)(CI)M"
   icacls D:\mail-services /grant "<cuenta>:(OI)(CI)RX"
   icacls D:\mail-services\config /inheritance:r /grant "<cuenta>:(OI)(CI)R" "Administrators:(OI)(CI)F"
   ```
4. **Base de datos**: crear el login de Windows de la cuenta en el SQL Server del entorno, darle acceso a la base `DataInsight` y pedir al DBA que corra `database/mail/001` a `004` (el esquema `mail`).
5. **Solo red interna (sin TLS)**: el servicio escucha HTTP en el puerto `5080` (`Kestrel:Endpoints:Http`). Es interno por decisión: nunca se publica a internet ni sale a internet (SMTP, SQL Server y Seq son internos). Sin TLS, la API key y el contenido de los correos viajan sin cifrar dentro de la red interna.
6. **DNS y firewall**: nombre DNS interno apuntando al servidor; regla de entrada para el puerto `5080` solo desde la red interna; sin regla de NAT ni publicación hacia internet. Salida hacia File Service: si el servidor de mail-services no está en la subred de ADFS-SERVER, agregar su IP a la regla de firewall del puerto `5090` de ADFS-SERVER.
7. **Configuración**: copiar `deploy/appsettings.Production.example.json` a `D:\mail-services\config\appsettings.Production.json` y completar los valores. Para `Smtp:Password` (y `Seq:ApiKey` si hace falta), **en ese servidor**:
   ```powershell
   .\protect-secret.ps1
   ```
   Haga lo mismo con `FileService:ApiKey` (o defínala como variable de entorno `FileService__ApiKey` del servicio; es la key nueva de FS-42 paso 7, con `files:read`, `files:write`, `files:check-access`) y complete `FileService:BaseUrl`. En Production la API no arranca sin ambos. Pegar la salida (`dpapi:…`) en el JSON. El cifrado es DPAPI `LocalMachine`: solo se descifra en esa misma máquina, por lo que el valor se genera en cada servidor. Cualquier proceso de esa máquina podría descifrarlo: la protección real es el permiso de la carpeta `config` (solo Administradores y la cuenta del servicio; `icacls <ruta>\config /inheritance:r /grant:r Administrators:F "<cuenta del servicio>:R"`). `TestMode:RedirectTo` debe quedar vacío en Producción. Este archivo nunca va a git.
8. **Instalar el servicio** (después de la primera publicación, para que exista `current\Mail.Api.exe`):
   ```powershell
   .\install-service.ps1 -Root D:\mail-services -ServiceName mail-services -Account DOMINIO\svc-mail-services$
   ```
   Con una cuenta normal pide la contraseña en una ventana (no se pasa por parámetro). El servicio queda con inicio automático retrasado y reinicio automático en los tres primeros fallos.
9. **Agente de Azure DevOps** del servidor (pool `modulos-datainsight`, agente `WAP-LR2`): su cuenta debe poder detener y arrancar el servicio y escribir en `D:\mail-services`. No guardar secretos en variables del pipeline.
10. **Agente de build** (`CTOSCANO-LAP`, pool `rhroulette-build`): debe correr con la cuenta del desarrollador (no como `NETWORK SERVICE`) para ver LocalDB, que usan las pruebas. Si LocalDB no está disponible el pipeline falla antes de las pruebas.
11. En Azure DevOps, crear el entorno `mail-services-pruebas` (se le pueden poner aprobaciones).
12. **Versión 1.3.0**: correr `database/mail/007_adjuntos_solo_file_service.sql` en `DataInsight` **antes** de publicarla (cancela los correos pendientes con adjunto en disco y borra esas filas). La carpeta `D:\mail-services\attachments` de versiones anteriores ya no se usa: se puede borrar después de verificar la publicación.

Como el servicio se instala apuntando a `current`, la primera vez se hace así: publicar (pipeline o a mano, A.2 o A.3; el arranque y la espera de `/health/live` fallarán porque el servicio aún no existe), correr `install-service.ps1` y arrancar el servicio.

### A.2 Publicar por pipeline

Ya no aplica: la etapa *Pruebas* publica en IIS (punto 2.1). Para este modelo, usar el `.zip` del artefacto de *Build*
y publicarlo a mano con `deploy.ps1` (A.3).

### A.3 Publicar a mano

Si el pipeline no está disponible. En el equipo de desarrollo (la documentación requiere Node.js 22 o superior):
```powershell
dotnet publish Mail.Api/Mail.Api.csproj -c Release -r win-x64 --self-contained true -o publish\app
cd docs-site; npm ci; npm run build; cd ..
Copy-Item -Recurse docs-site\dist publish\app\docs-site
Compress-Archive -Path publish\app\* -DestinationPath mail-services-<versión>.zip
```
Copiar el `.zip` y `deploy\*.ps1` al servidor y, como administrador:
```powershell
.\deploy.ps1 -Package .\mail-services-<versión>.zip -Version <versión> -Root D:\mail-services -ServiceName mail-services
```
`deploy.ps1` falla si la versión ya existe o si falta `config\appsettings.Production.json`. Conserva las últimas 5 versiones (`-Keep`), sin borrar la actual ni la anterior.

### A.4 Volver atrás

Siempre en el servidor, como administrador (no hay vuelta atrás por pipeline):
```powershell
.\rollback.ps1 -Root D:\mail-services -ServiceName mail-services
```
Vuelve a la versión anotada en `releases\previous.txt`; con `-Version <versión>` vuelve a otra. No borra la versión fallida. Cuándo hacerlo: `deploy.ps1` no logra que `/health/live` responda, o después de publicar `/health/ready` o los correos fallan y no se resuelve rápido.
