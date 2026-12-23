# Acciones del desarrollador — primera publicación de `mail-services` en pruebas (ES-9)

Lista de lo que hay que hacer **a mano** antes y durante la primera publicación en el servidor de pruebas (`WAP-LR2`).
La API se aloja en **IIS** (sitio y pool `mail-services`, puerto `5080`) y se configura con el **Administrador de IIS** y
el **Explorador de archivos**; PowerShell solo donde no hay pantalla. El detalle de cada paso, con cada campo y su
valor, está en [despliegue](../despliegue.md). Los valores entre `<…>` son del entorno y **no** se escriben
en el repositorio (ni secretos, ni IP, ni contraseñas).

Orden recomendado: 1 → 2 → 3 → 4 → 5 → 6. Marcar cada casilla al terminar.

---

## 1. Repositorio (GitHub)

- [x] Commit de los issues pendientes y **push** de la rama que se va a publicar (`develop`) a `github.com/DevLaRoca/Email_Services`. El pipeline compila lo que está en GitHub, no lo local.
- [x] Confirmar que **no** se suben: `docs/.obsidian/workspace.json`, `appsettings.Production.json` ni ningún `dpapi:` real.
- [ ] Permitir que Azure DevOps lea el repositorio: al crear el pipeline (punto 2) Azure pide autorizar la **Azure Pipelines GitHub App** o una conexión OAuth sobre la organización `DevLaRoca`. Si la organización restringe apps, pedir a un administrador de GitHub que la apruebe para el repo `Email_Services`.

## 2. Azure DevOps

Se trabaja en `develop`, se abre PR hacia `qa` (solo *Build*) y cada merge en `qa` corre el pipeline completo: *Build* compila y prueba en `CTOSCANO-LAP`, y *Pruebas* publica en IIS desde
el agente `WAP-LR2` con `deploy-iis.ps1`. Lo de IIS (pool, sitio, variables) se prepara a mano una vez (punto 3).

- [x] **Crear el pipeline**: Pipelines → New pipeline → GitHub → `DevLaRoca/Email_Services` → *Existing Azure Pipelines YAML file* → rama `develop`, ruta `/azure-pipelines.yml`. Guardar sin ejecutar. Nombre sugerido: `mail-services`.
- [x] **Permisos de recursos**: en la primera ejecución Azure muestra "This pipeline needs permission to access a resource". Dar **Permit** a los pools `rhroulette-build` y `modulos-datainsight` y al entorno `mail-services-pruebas`.
- [x] **Agente de build** `CTOSCANO-LAP` (pool `rhroulette-build`):
  - [x] En línea en Agent pools.
  - [x] Corre con **tu cuenta de Windows**, no como `NETWORK SERVICE`. Si está como servicio, reconfigurarlo con `config.cmd` usando tu cuenta. Sin eso no ve LocalDB, y la etapa *Build* falla en *Verificar LocalDB*.
  - [x] Tiene el SDK de .NET 10 (`dotnet --version` en esa máquina).
  - [x] `sqllocaldb info MSSQLLocalDB` funciona con esa cuenta.
  - [x] Node.js: no hace falta por ahora. El pipeline no arma la documentación técnica (`/docs/` responde `404`).
- [ ] **Entorno** `mail-services-pruebas`: Pipelines → Environments → New environment (tipo *None*). Opcional: *Approvals and checks* con tu usuario, si no quieres que cada merge publique sin preguntar.
- [ ] **Agente de despliegue** `WAP-LR2` (pool `modulos-datainsight`), despliegue §1.10:
  - [ ] En línea en Agent pools.
  - [ ] Su cuenta es **administrador local** del servidor: `deploy-iis.ps1` cambia la ruta del sitio y reinicia el pool.
- [ ] Si el sitio, el pool o la carpeta no se llaman `mail-services` y `D:\mail-services`, cambiar los valores por defecto de `iisSite`, `iisAppPool` y `deployRoot` en `azure-pipelines.yml`.
- [x] No crear variables secretas en el pipeline: los secretos viven solo en el servidor, en las variables de entorno del pool (`dpapi:`).

## 3. Servidor de pruebas (`WAP-LR2`)

Todo como administrador. Detalle de cada paso en [despliegue §1](../despliegue.md#1-preparar-el-servidor-una-vez-por-servidor).

- [x] Existe la unidad `D:`. Si no, usar otra ruta en todos los pasos.
- [x] **Hosting Bundle** de ASP.NET Core 10 instalado y `iisreset`. En el Administrador de IIS → servidor → **Módulos** aparece `AspNetCoreModuleV2` (despliegue §1.1).
- [x] **Carpetas** con el Explorador: `D:\mail-services\releases` y `D:\mail-services\logs` (§1.2). No hay carpeta de configuración.
- [x] **Identidad del pool** (§1.3): elegir A (gMSA, pedirla a infraestructura), B (cuenta de dominio normal) o C (identidad del pool de IIS, sin pedir nada) y anotar los tres nombres de la tabla de §1.3: identidad del pool, nombre para los permisos de carpetas y login de SQL.
- [x] **Pool** `mail-services` en el Administrador de IIS (§1.4):
  - [ ] *Sin código administrado*, canalización integrada.
  - [ ] Modo de inicio `AlwaysRunning`.
  - [ ] Identidad según §1.3: A y B → *Cuenta personalizada* (gMSA por PowerShell, comando en §1.4); C → dejar `ApplicationPoolIdentity`.
  - [ ] Tiempo de inactividad `0`, cargar perfil de usuario `True`.
  - [ ] Reciclaje regular `0` y reciclaje superpuesto deshabilitado.
- [x] **Permisos** con el Explorador → Propiedades → Seguridad (§1.5):
  - [ ] `D:\mail-services`: Lectura y ejecución.
  - [ ] `logs`: Modificar.
- [x] **Firewall** (§1.7):
  - [ ] Regla de entrada TCP `5080` solo desde la red interna. Nada publicado ni saliendo a internet.
  - [ ] `curl.exe -s -o NUL -w "%{http_code}" http://ADFS-SERVER:5090/health/ready` da `200`. Si no, agregar la IP del servidor a la regla `file-services 5090` de `ADFS-SERVER`.
- [ ] **DNS interno** (opcional para pruebas): nombre apuntando al servidor. Si no hay, usar el nombre del equipo.
- [x] **Configuración, toda en variables de entorno del pool** (§1.8). No hay `appsettings.Production.json`:
  - [ ] Cifrar **en este servidor** la contraseña SMTP y la key de File Service (y la de Seq si la pide) con el bloque de PowerShell.
  - [ ] Administrador de IIS → servidor → **Editor de configuración** → `system.applicationHost/applicationPools` → pool → `environmentVariables`.
  - [ ] Agregar las variables de la tabla de §1.8:
    - [ ] `ConnectionStrings__Mail` → instancia SQL de pruebas, base `DataInsight`.
    - [ ] `Smtp__Host`, `Smtp__Port`, `Smtp__User`, `Smtp__FromAddress`, `Smtp__FromName`.
    - [ ] `Smtp__Password` → `dpapi:…`.
    - [ ] `FileService__BaseUrl` → `http://ADFS-SERVER:5090`, o `http://localhost:5090` si File Service corre en el mismo servidor.
    - [ ] `FileService__ApiKey` → `dpapi:…`.
    - [ ] `Logging__File__Path` → `D:\mail-services\logs\mail-services-.log`.
    - [ ] `TestMode__RedirectTo` → **tu correo** mientras se prueba, para que ningún correo llegue a destinatarios reales.
    - [ ] `Monitoring__AllowedNetworks__0` → IP del Prometheus de pruebas. No crearla si Prometheus corre en este mismo servidor.
    - [ ] `Seq__ServerUrl` (y `Seq__ApiKey` → `dpapi:…` si Seq la pide).
  - [ ] **Aplicar** y **Reciclar** el pool.
  - [ ] Verificar los nombres con el comando de §1.8: dos guiones bajos, escritos igual.

## 4. Base de datos (SQL Server de pruebas)

- [x] Crear el **login de Windows** con el nombre de §1.3 y darle acceso a `DataInsight`, solo sobre el esquema `mail` (pasos en SSMS en [despliegue §1.6](../despliegue.md#16-base-de-datos)).
- [x] Correr tú `database/mail/001` a `007` en `DataInsight` de pruebas, en orden, si no se corrieron ya. No hace falta pedirlo al DBA. Todos se pueden correr más de una vez.
- [x] Dar de alta al menos **una API key** para probar (ver `docs/servicio-correo.md` → *Alta de una API key*): generar la key con PowerShell, insertar solo el hash en `mail.ApiClient` y guardar la key en tu gestor de contraseñas, nunca en el repo.

## 5. Primera publicación

Detalle en [despliegue §1.9](../despliegue.md#19-sitio-web) y [§2.1](../despliegue.md#21-automático-pr-y-merge-en-qa).

1. [x] Crear el **sitio** una vez (despliegue §1.9):
   - [x] Carpeta vacía `D:\mail-services\releases\inicial`.
   - [x] Administrador de IIS → **Sitios → Agregar sitio web…** → nombre `mail-services`, pool `mail-services`, ruta física `D:\mail-services\releases\inicial`, enlace `http`, puerto `5080`, sin nombre de host.
   - [x] En el sitio → **Configuración avanzada** → **Precarga habilitada** = `True`.
2. [x] PR de `develop` hacia `qa` y merge → el pipeline arranca solo. También sirve **Run pipeline** → rama `qa`, con las dos etapas.
3. [x] *Build* en verde.
4. [x] *Pruebas*: aprobar si el entorno lo pide. El paso *Desplegar en IIS* termina con `Version <versión> en linea`.
5. [x] En el Administrador de IIS, la ruta física del sitio ahora es `D:\mail-services\releases\<versión>`.

## 6. Verificación y monitoreo

- [x] En el servidor: `curl.exe -s http://localhost:5080/health/ready | jq` (si da `400 Invalid Hostname`, ver despliegue §4) → `"status": "Healthy"`, versión `1.3.0+<commit>`, y `database`, `smtp`, `queue` y `fileservice` en `Healthy`. Si no arranca, ver "Si no arranca" en [despliegue §4](../despliegue.md#4-verificar-después-de-publicar).
- [x] `Invoke-WebRequest http://<servidor>:5080/health/live` desde otro equipo de la red → `200`.
- [x] `/metrics` y `/health/ready` desde una IP **no** permitida → `404`.
- [ ] `POST /v1/emails` con la API key de prueba, con y sin adjunto base64 → `202`, y el correo llega a `TestMode:RedirectTo`. Comandos exactos en [despliegue §4, *Correo de prueba*](../despliegue.md#4-verificar-después-de-publicar).
- [ ] El envío sigue sin peticiones: espera 25 minutos sin usar la API, manda un correo y confirma que sale en menos de un minuto. Así se comprueba que el pool no se apaga (`AlwaysRunning` y tiempo de inactividad `0`).
- [ ] Seq y `D:\mail-services\logs` sin errores desde el arranque.
- [ ] **Vuelta atrás probada** ([despliegue §3](../despliegue.md#3-volver-atrás)):
  - [ ] Publicar una segunda versión (otro merge en `qa`, o **Run pipeline** en `qa`).
  - [ ] Volver a poner la ruta física de la primera (la dice `D:\mail-services\releases\previous.txt`) y reciclar el pool.
  - [ ] `/health/ready` muestra la versión anterior.
- [ ] **Prometheus de pruebas**: agregar el job de `deploy/prometheus-scrape.example.yml` (`http://<servidor>:5080/metrics`, 30 s) y confirmar que el target está `UP`.
- [ ] **Grafana de pruebas**: importar `deploy/grafana/mail-services-dashboard.json` con el datasource de Prometheus. Los paneles muestran datos.
- [ ] **Alertas de Grafana** con punto de contacto **Teams** (reglas en [despliegue §5](../despliegue.md#5-monitoreo)): servicio caído, cola atascada, SMTP fallando. Disparar una de prueba y confirmar que llega al canal.
- [ ] Anotar la fecha de la primera publicación en la tabla de [despliegue §7](../despliegue.md#7-primera-publicación) y en el historial de `docs/servicio-correo.md` §12.

Con todo marcado: `/flow:end-task ES-9`. Producción (`WAP-LR1`) va aparte: ES-16 (monitoreo) y ES-17 (CD avanzado).
