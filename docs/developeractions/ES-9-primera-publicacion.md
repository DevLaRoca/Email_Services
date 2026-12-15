# Acciones del desarrollador — primera publicación de `csd-mail` en pruebas (ES-9)

Lista de lo que hay que hacer **a mano**, fuera del código, antes y durante la primera publicación en el servidor de pruebas (`WAP-LR2`). El detalle de cada comando está en [despliegue](../despliegue.md). Los valores entre `<…>` son del entorno y **no** se escriben en el repositorio (ni secretos, ni IP, ni contraseñas).

Orden recomendado: 1 → 2 → 3 → 4 → 5 → 6. Marcar cada casilla al terminar.

---

## 1. Repositorio (GitHub)

- [ ] Hacer commit de ES-9 (`/flow:end-task ES-9`) y **push** de la rama que se va a publicar (`develop`) a `github.com/DevLaRoca/Email_Services`. El pipeline compila lo que está en GitHub, no lo local.
- [ ] Confirmar que **no** se suben: `docs/.obsidian/workspace.json`, `appsettings.Production.json` ni ningún `dpapi:` real.
- [ ] Permitir que Azure DevOps lea el repositorio: al crear el pipeline (punto 2) Azure pide autorizar la **Azure Pipelines GitHub App** o una conexión OAuth sobre la organización `DevLaRoca`. Si la organización restringe apps, pedir a un administrador de GitHub que la apruebe para el repo `Email_Services`.
- [ ] (Opcional) Si `develop` tiene protección de rama con checks obligatorios, no hace falta agregar el pipeline como check: es manual (`trigger: none`, `pr: none`).

## 2. Azure DevOps

- [ ] **Crear el pipeline**: Pipelines → New pipeline → GitHub → `DevLaRoca/Email_Services` → *Existing Azure Pipelines YAML file* → rama `develop`, ruta `/azure-pipelines.yml`. Guardar sin ejecutar. Nombre sugerido: `csd-mail`.
- [ ] **Entorno** `csd-mail-pruebas`: Pipelines → Environments → New environment (tipo *None*). Opcional: agregar *Approvals and checks* con tu usuario como aprobador.
- [ ] **Permisos de recursos**: en la primera ejecución Azure muestra "This pipeline needs permission to access a resource". Dar **Permit** a los pools `rhroulette-build` y `modulos-datainsight` y al entorno `csd-mail-pruebas`. (O hacerlo antes desde Project settings → Agent pools → pool → Security → Pipeline permissions.)
- [ ] **Agente de build** `CTOSCANO-LAP` (pool `rhroulette-build`):
  - [ ] En línea en Agent pools.
  - [ ] Corre con **tu cuenta de Windows**, no como `NETWORK SERVICE` (si está como servicio, reconfigurarlo con `config.cmd` usando tu cuenta). Sin eso no ve LocalDB y la etapa Build falla en *Verificar LocalDB*.
  - [ ] Tiene el SDK de .NET 10 (`dotnet --version` en esa máquina).
  - [ ] `sqllocaldb info MSSQLLocalDB` funciona con esa cuenta.
- [ ] **Agente de despliegue** `WAP-LR2` (pool `modulos-datainsight`):
  - [ ] En línea en Agent pools.
  - [ ] Su cuenta es **administrador local** del servidor: `deploy.ps1` tiene `#Requires -RunAsAdministrator` y detiene/arranca el servicio y escribe en `D:\csd-mail`.
- [ ] No crear variables secretas en el pipeline: los secretos viven solo en el servidor (`config\appsettings.Production.json` con `dpapi:`).

## 3. Servidor de pruebas (`WAP-LR2`)

Todo como administrador. Detalle en [despliegue §1](../despliegue.md#1-preparar-un-servidor-una-vez-por-servidor).

- [ ] Existe la unidad `D:` (si no, usar otra ruta y pasar `-Root` en el pipeline y los scripts).
- [ ] Carpetas `D:\csd-mail\{releases,config,attachments,logs,reports}`.
- [ ] **Cuenta del servicio**: gMSA `DOMINIO\svc-csd-mail$` (pedir a infraestructura) o una cuenta de dominio normal. Anotar cuál.
- [ ] **Permisos** de carpetas para la cuenta del servicio (`icacls`, ver despliegue §1.3): escritura en `attachments` y `logs`; lectura en el resto; `config` solo cuenta del servicio y Administradores.
- [ ] **Firewall**: regla de entrada TCP `5080` solo desde la red interna. Nada publicado ni saliendo a internet.
- [ ] **DNS interno** (opcional para pruebas): nombre apuntando al servidor; si no, usar el nombre del equipo.
- [ ] **Configuración**: copiar `deploy/appsettings.Production.example.json` a `D:\csd-mail\config\appsettings.Production.json` y completar:
  - [ ] `ConnectionStrings:Mail` → instancia SQL de pruebas, base `DataInsight`.
  - [ ] `Smtp:Host`, `Port`, `User`, `FromAddress`, `FromName`.
  - [ ] `Smtp:Password` → correr `protect-secret.ps1` **en este servidor** y pegar el `dpapi:…`.
  - [ ] `TestMode:RedirectTo` → **tu correo** mientras se prueba, para que ningún correo llegue a destinatarios reales.
  - [ ] `Monitoring:AllowedNetworks` → IP del Prometheus de pruebas; vacío si Prometheus corre en este mismo servidor.
  - [ ] `Seq:ServerUrl` (y `Seq:ApiKey` cifrada con `dpapi:` si Seq la pide).
- [ ] Copiar los scripts de `deploy/*.ps1` a una carpeta del servidor (p. ej. `D:\csd-mail\scripts`) para `install-service.ps1`, `protect-secret.ps1` y `rollback.ps1`.

## 4. Base de datos (SQL Server de pruebas)

- [ ] Crear el **login de Windows** de la cuenta del servicio y darle acceso a `DataInsight` (permisos sobre el esquema `mail`).
- [ ] Correr tú `database/mail/001` a `005` en `DataInsight` de pruebas, en orden (si no se corrieron ya); no hace falta pedirlo al DBA.
- [ ] Dar de alta al menos **una API key** para probar (ver `docs/servicio-correo.md` → *Alta de una API key*): generar la key con PowerShell, insertar solo el hash en `mail.ApiClient` y guardar la key en tu gestor de contraseñas, nunca en el repo.

## 5. Primera publicación

El servicio se instala apuntando a `D:\csd-mail\current`, que solo existe después de publicar. Por eso la primera vez va así:

1. [ ] En Azure DevOps: **Run pipeline** → rama `develop` → parámetros por defecto.
2. [ ] Etapa **Build** en verde (compilar, LocalDB, pruebas, publicar, artefacto `csd-mail`).
3. [ ] Etapa **Pruebas**: aprobar si el entorno lo pide. **Esta primera vez falla** en *Arrancando csd-mail* porque el servicio aún no existe; es esperado. Verificar que se creó `D:\csd-mail\releases\<versión>` y `D:\csd-mail\current`.
4. [ ] En el servidor: `.\install-service.ps1 -Root D:\csd-mail -ServiceName csd-mail -Account <cuenta del servicio>` (con cuenta normal pide la contraseña en una ventana).
5. [ ] `Start-Service csd-mail`.
6. [ ] **Re-ejecutar** el pipeline: ahora la etapa Pruebas debe terminar en verde.

## 6. Verificación y monitoreo

- [ ] `Invoke-WebRequest http://<servidor>:5080/health/live` → 200.
- [ ] `/health/ready` desde el propio servidor → `database`, `smtp`, `queue` en `Healthy` y versión `1.1.0-b<BuildId>`.
- [ ] `/metrics` y `/health/ready` desde una IP **no** permitida → 404.
- [ ] `POST /v1/emails` con la API key de prueba → `202`, y el correo llega a `TestMode:RedirectTo`.
- [ ] Seq y `D:\csd-mail\logs` sin errores desde el arranque.
- [ ] **Vuelta atrás probada**: publicar una segunda versión y correr `.\rollback.ps1 -Root D:\csd-mail -ServiceName csd-mail`; `/health/ready` muestra la versión anterior.
- [ ] **Prometheus de pruebas**: agregar el job de `deploy/prometheus-scrape.example.yml` (`http://<servidor>:5080/metrics`, 30 s) y confirmar que el target está `UP`.
- [ ] **Grafana de pruebas**: importar `deploy/grafana/csd-mail-dashboard.json` con el datasource de Prometheus; los paneles muestran datos.
- [ ] **Alertas de Grafana** con punto de contacto **Teams** (reglas en [despliegue §6](../despliegue.md#6-monitoreo)): servicio caído, cola atascada, SMTP fallando. Disparar una de prueba y confirmar que llega al canal.
- [ ] Anotar la fecha de la primera publicación en la tabla de [despliegue §8](../despliegue.md#8-primera-publicación) y en el historial de `docs/servicio-correo.md` §12.

Con todo marcado: `/flow:end-task ES-9`. Producción (`WAP-LR1`) va aparte: ES-16 (monitoreo) y ES-17 (CD avanzado).
