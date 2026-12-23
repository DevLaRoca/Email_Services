# Spec — ES-9: Despliegue y operación

**Tipo:** código · **Impacto:** alto · **Ejecutor:** implement
**Depende de:** ES-6 — `/health/ready` y `/metrics` (ya en `develop`).

**Decisiones del usuario (2026-12-15):** DPAPI con llave de la máquina (`LocalMachine`). Publicación autocontenida `win-x64` por **CI/CD en Azure DevOps** con dos agentes propios: uno de build (equipo del desarrollador) y uno de despliegue en el servidor de pruebas. El usuario tiene acceso a los servidores de pruebas y Producción y prepara él mismo el servidor (no hay solicitud a IT). **Primero se publica en pruebas**; Producción queda documentada para después. Pruebas ya tiene Prometheus y Grafana; Producción no (se crea una instancia nueva de Grafana en el mismo pool del servicio: fuera de este issue).

## Context files leídos
<!-- la llena el hook context_read al leer cada context file con Read; no editar a mano -->
- [[architecture-context]] <!-- hook -->

## Qué cambia
- **Objetivo: la primera publicación en pruebas (`WAP-LR2`) para empezar a probar.** Pipeline y scripts sencillos a propósito. Infraestructura como código, IIS, blue-green, staging, rollback automático y etapa de Producción van en **ES-17** (no implementar nada de eso aquí).
- **Secretos con DPAPI:** cualquier valor de configuración que empiece con `dpapi:` se descifra al arrancar (DPAPI, ámbito `LocalMachine`, entropía fija `csd-mail`). Así `Smtp:Password` (y `Seq:ApiKey` si hace falta) viven cifrados en `appsettings.Production.json` del servidor, fuera de git. Un valor `dpapi:` inválido corta el arranque con un error que nombra la clave, nunca el valor.
- **Monitoreo solo desde IP permitidas:** `Monitoring:AllowedNetworks` (lista de IP o CIDR). Si tiene valores, `/health/ready` y `/metrics` responden `404` a cualquier otra IP (loopback siempre permitido). Vacía = sin restricción solo en Development; fuera de Development, vacía = solo loopback, con un Warning al arrancar (cambio por revisión de seguridad).
- **CI/CD:** `azure-pipelines.yml` con dos etapas: *Build* en el agente de build (tests, `dotnet publish` autocontenido `win-x64`, `.zip` como artefacto con los scripts de `deploy/`) y *Pruebas* en el agente del servidor de pruebas (despliega con `deploy/deploy.ps1`). Se ejecuta a mano (`trigger: none`).
- **Publicación y vuelta atrás:** `deploy.ps1` descomprime en `D:\csd-mail\releases\{versión}`, cambia la unión `D:\csd-mail\current` y reinicia el servicio; `rollback.ps1` vuelve a apuntar `current` a la versión anterior. Instalación del servicio con recuperación automática en los tres fallos.
- **Documento de publicación:** `docs/despliegue.md` con todo el proceso (preparar un servidor, primera instalación, publicar por pipeline, publicar a mano, volver atrás, verificar, Producción) para futuras publicaciones.
- **Grafana y Prometheus:** dashboard JSON y ejemplo de scrape en `deploy/`. El servicio es **solo interno, sin TLS**: Kestrel escucha HTTP en `5080`; nunca se publica ni sale a internet (decisión del usuario 2026-12-15).
- Versión del servicio `1.0.0`.

## Archivos
| Archivo | Acción | Qué / por qué |
|---|---|---|
| `Directory.Packages.props` | modificar | Grupo `<!-- Despliegue (Fase 9) -->` con `System.Security.Cryptography.ProtectedData` `10.0.15`. |
| `Directory.Build.props` | modificar | `VersionPrefix` `0.1.0` → `1.0.0`. |
| `Mail.Api/Mail.Api.csproj` | modificar | `PackageReference Include="System.Security.Cryptography.ProtectedData"`. |
| `Mail.Api/Configuration/DpapiSecrets.cs` | crear | Ver Contratos. Carpeta nueva `Configuration/`: solo usa `Microsoft.Extensions.Configuration`; no usa ninguna otra carpeta del proyecto. |
| `Mail.Api/Observability/MonitoringOptions.cs` | crear | `MonitoringOptions` (separado del middleware, como `HealthOptions`). |
| `Mail.Api/Observability/MonitoringAccess.cs` | crear | El middleware que restringe `/health/ready` y `/metrics` (ver Contratos). |
| `Mail.Api/Observability/ObservabilitySetup.cs` | modificar | `AddMailObservability`: `services.Configure<MonitoringOptions>(configuration.GetSection("Monitoring"))`. `MapMailObservability`: sin cambios en los endpoints. Agregar `public static WebApplication UseMailMonitoringAccess(this WebApplication app)` que registra el middleware y loguea el Warning si la lista está vacía fuera de Development. |
| `Mail.Api/Program.cs` | modificar | (1) Justo después de `WebApplication.CreateBuilder(args)` y antes de cualquier `Add…`: `builder.Configuration.AddDpapiSecrets();`. (2) `app.UseMailMonitoringAccess();` inmediatamente después de `app.UseMiddleware<CorrelationIdMiddleware>();` (antes del rate limiter y de la autenticación). Nada más cambia. |
| `Mail.Api/appsettings.json` | modificar | Sección `"Monitoring": { "AllowedNetworks": [] }`. |
| `Mail.Test/Configuration/DpapiSecretsTests.cs` | crear | Ver Aceptación. `Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI solo en Windows")`. Usa `ConfigurationBuilder` + `AddInMemoryCollection`, sin host. |
| `Mail.Test/Observability/MonitoringAccessTests.cs` | crear | Ver Aceptación. Con `TestApiFactory` (sin BD) y `Monitoring:AllowedNetworks:0` por `UseSetting`. Para simular la IP de origen: un `IStartupFilter` registrado en `ConfigureTestServices` que, antes del pipeline, toma el header de prueba `X-Test-Remote-Ip` y lo pone en `context.Connection.RemoteIpAddress`. Si `TestApiFactory` no permite pasar settings, crear la subclase en el mismo archivo. |
| `azure-pipelines.yml` | crear | Ver *Pipeline*. |
| `docs/despliegue.md` | crear | Procedimiento completo (ver *Procedimiento*). |
| `deploy/deploy.ps1` | crear | Ver *Scripts*. |
| `deploy/install-service.ps1` | crear | Ver *Scripts*. |
| `deploy/rollback.ps1` | crear | Ver *Scripts*. |
| `deploy/protect-secret.ps1` | crear | Ver *Scripts*. |
| `deploy/appsettings.Production.example.json` | crear | Plantilla sin secretos reales (ver *Configuración de Producción*); sirve para pruebas y Producción. |
| `deploy/prometheus-scrape.example.yml` | crear | Job `csd-mail`, `scheme: http`, `metrics_path: /metrics`, `scrape_interval: 30s`, target `<nombre DNS o IP>:5080`. |
| `deploy/grafana/csd-mail-dashboard.json` | crear | Dashboard importable (ver *Dashboard*). |
| `docs/servicio-correo.md` | modificar | Encabezado: Estado `propuesto` → `1.0.0 — listo para instalar`. §7: claves `Monitoring:AllowedNetworks`, prefijo `dpapi:` y `Kestrel:Endpoints:Http` (`http://*:5080`, solo red interna). §8: el dashboard está en `deploy/grafana/`. §10 Runbook: entradas "Publicar una versión" y "Volver a la versión anterior" que remiten a `docs/despliegue.md`. §11: quitar/ajustar la deuda de `/metrics` anónimo (queda restringido por IP). §12: fila `1.0.0`. |
| `docs/context/architecture-context.md` | modificar | Carpeta `Configuration/` (secretos DPAPI), `deploy/` (scripts, dashboard), `azure-pipelines.yml` y `docs/despliegue.md`; `/health/ready` y `/metrics` restringidos por `Monitoring:AllowedNetworks`. |

## Contratos
```csharp
// Mail.Api/Configuration/DpapiSecrets.cs
namespace Mail.Api.Configuration;

public static class DpapiSecrets
{
    public const string Prefix = "dpapi:";
    internal static readonly byte[] Entropy = "csd-mail"u8.ToArray();

    // Recorre configuration.AsEnumerable(); por cada clave cuyo valor empiece con Prefix (ordinal),
    // descifra y agrega una fuente en memoria AL FINAL (gana sobre las demás) con el texto plano.
    // Sin valores dpapi: → no agrega nada (también fuera de Windows).
    // Con valores dpapi: fuera de Windows → InvalidOperationException("La clave '{key}' usa dpapi: y DPAPI solo existe en Windows").
    // Base64 inválido o descifrado fallido → InvalidOperationException("No se pudo descifrar la clave '{key}' (dpapi:)") con la excepción original como InnerException.
    // El mensaje NUNCA incluye el valor (ni cifrado ni plano).
    public static IConfigurationManager AddDpapiSecrets(this IConfigurationManager configuration);

    // Para tests y para documentar el formato: "dpapi:" + Base64(ProtectedData.Protect(UTF8(plain), Entropy, LocalMachine)).
    [SupportedOSPlatform("windows")]
    internal static string Protect(string plain);

    [SupportedOSPlatform("windows")]
    internal static string Unprotect(string protectedValue);
}
```
- Llamadas a `ProtectedData` solo dentro de `if (OperatingSystem.IsWindows())` o en métodos `[SupportedOSPlatform("windows")]` (analizador CA1416 con `TreatWarningsAsErrors`).
- `ConfigurationManager` implementa `IConfigurationManager` (`builder.Configuration`). Si el tipo de retorno complica, usar `ConfigurationManager` directo; lo importante es el uso en `Program.cs`.

```csharp
// Mail.Api/Observability/MonitoringAccess.cs
namespace Mail.Api.Observability;

public sealed class MonitoringOptions
{
    public IList<string> AllowedNetworks { get; } = new List<string>();   // "10.0.5.20", "10.0.6.0/24", "::1"
}

internal sealed class MonitoringAccessMiddleware(RequestDelegate next, IOptions<MonitoringOptions> options, ILogger<MonitoringAccessMiddleware> logger)
{
    public Task InvokeAsync(HttpContext context);
}
```
- Rutas protegidas: `context.Request.Path` igual (sin distinguir mayúsculas) a `/health/ready` o `/metrics`. Cualquier otra ruta pasa sin mirar (incluida `/health/live`).
- Lista vacía → pasa todo en Development; en otro ambiente solo loopback.
- Lista con valores: las entradas se parsean **una vez** (en el constructor) con `IPNetwork.TryParse` (CIDR) o, si no tiene `/`, `IPAddress.TryParse` → red /32 o /128. Una entrada inválida → `InvalidOperationException("Monitoring:AllowedNetworks tiene un valor inválido: '{entrada}'")` al construir (falla al arrancar, no en silencio).
- IP de origen = `context.Connection.RemoteIpAddress`; si es IPv4 mapeada a IPv6, `MapToIPv4()`. Permitida si es loopback (`IPAddress.IsLoopback`) o si alguna red la contiene. `null` → no permitida.
- No permitida → `404` con cuerpo vacío (no revela que el endpoint existe) y log `Debug` con la IP. No `403`.
- Logs con `LoggerMessage` (CA1848).

### Configuración de Producción (`deploy/appsettings.Production.example.json`)
Solo las claves que cambian respecto a `appsettings.json`, con valores de ejemplo o `[pendiente]` y las explicaciones en `docs/despliegue.md`, no en el JSON:
- `Kestrel:Endpoints:Http`: `Url` `http://*:5080`. Sin HTTPS ni certificado (servicio solo interno). `Program.cs` deja de llamar a `UseHttpsRedirection`.
- `ConnectionStrings:Mail`: `Server=<instancia>;Database=DataInsight;Integrated Security=True;TrustServerCertificate=True;Application Name=csd-mail` (autenticación de Windows con la cuenta del servicio: sin contraseña).
- `Smtp`: `Host`, `Port`, `User`, `Password` = `"dpapi:<generado con protect-secret.ps1>"`, `FromAddress`, `FromName`.
- `Attachments:Path` `D:\\csd-mail\\attachments`; `Logging:File:Path` `D:\\csd-mail\\logs\\csd-mail-.log`; `Reports:StubPath` `D:\\csd-mail\\reports`.
- `TestMode:RedirectTo` `""` (vacío en Producción).
- `Monitoring:AllowedNetworks`: `["<IP de Prometheus>"]` (vacío si Prometheus corre en el mismo servidor: loopback ya está permitido).
- `Seq:ServerUrl` si existe.

### Pipeline (`azure-pipelines.yml`)
- `trigger: none`, `pr: none` (se corre a mano, eligiendo la rama). Parámetros con estos valores por defecto: `buildPool` `rhroulette-build` / `buildAgent` `CTOSCANO-LAP` (equipo del desarrollador) y `deployPool` `modulos-datainsight` / `deployAgent` `WAP-LR2` (servidor de pruebas). En ese pool también está `WAP-LR1` (Producción): **no** se usa en este issue. Cada job usa `pool: { name: <pool>, demands: [ Agent.Name -equals <agente> ] }`.
- Variable `version`: `VersionPrefix` leída de `Directory.Build.props` en un paso PowerShell + `-b$(Build.BuildId)` (ej. `1.0.0-b123`), expuesta con `##vso[task.setvariable …;isOutput=true]` para la etapa siguiente.
- **Etapa `Build`** (agente de build; ya tiene el SDK que fija `global.json`, sin `UseDotNet`):
  1. `dotnet build Mail.Services.slnx -c Release`.
  2. Paso que verifica LocalDB antes de los tests (`sqllocaldb info MSSQLLocalDB`; si no existe o falla, `sqllocaldb create MSSQLLocalDB -s`; si sigue fallando, **error** con el mensaje "LocalDB no disponible para la cuenta del agente"). Decisión del usuario: los tests corren contra LocalDB en el agente de build; sin LocalDB los tests de BD se omitirían en silencio, por eso el pipeline falla antes. `docs/despliegue.md` aclara que el agente `CTOSCANO-LAP` debe correr con la cuenta del desarrollador (no como `NETWORK SERVICE`) para ver LocalDB.
  3. `dotnet test --project Mail.Test/Mail.Test.csproj -c Release --no-build`.
  4. `dotnet publish Mail.Api/Mail.Api.csproj -c Release -r win-x64 --self-contained true -o $(Build.ArtifactStagingDirectory)/app`.
  5. Copiar `deploy/*.ps1 a `$(Build.ArtifactStagingDirectory)/scripts`.
  6. `ArchiveFiles@2 de `app` → `csd-mail-$(version).zip`; `PublishPipelineArtifact@1` con el `.zip` y `scripts` (artefacto `csd-mail`).
- **Etapa `Pruebas`** (`dependsOn: Build`), job `deployment` con `environment: csd-mail-pruebas` (el usuario puede ponerle aprobaciones en Azure DevOps): descarga el artefacto y ejecuta `scripts/deploy.ps1 -Package <zip> -Version $(version) -Root D:\csd-mail -ServiceName csd-mail`.
- Sin etapa de Producción todavía: `docs/despliegue.md` explica cómo agregarla (agente `WAP-LR1` del pool `modulos-datainsight`, `environment: csd-mail-produccion` con aprobación).
- Sin secretos en el YAML: la configuración de cada servidor vive en `D:\csd-mail\config\appsettings.Production.json` del propio servidor.

### Scripts (`deploy/`)
PowerShell 5.1 compatible, `Set-StrictMode -Version Latest`, `$ErrorActionPreference = 'Stop'`, `#Requires -RunAsAdministrator` en los que tocan el servicio, parámetros con valores por defecto, sin secretos en el código ni en la salida. Corren igual desde el pipeline que a mano en el servidor.
- **`deploy.ps1`** `-Package <zip>`, `-Version`, `-Root D:\csd-mail`, `-ServiceName csd-mail`, `-Keep 5`:
  1. Descomprime en `<Root>\releases\<Version>` (falla si ya existe).
  2. Copia `<Root>\config\appsettings.Production.json` dentro de esa carpeta (falla si no existe).
  3. Guarda en `<Root>\releases\previous.txt` a qué versión apuntaba `current` (si existía).
  4. Detiene el servicio, re-apunta la unión `<Root>\current` (borrar la unión sin borrar su destino; `New-Item -ItemType Junction`) y arranca el servicio.
  5. Espera hasta 60 s a que `/health/live` responda 200 en `http://localhost:$Port` (parámetro `-Port`, por defecto `5080`). Si no responde: sale con error y sugiere `rollback.ps1`; **no** vuelve atrás solo.
  6. Borra versiones viejas dejando las últimas `-Keep`, nunca la de `current` ni la de `previous.txt`.
- **`install-service.ps1`** `-Root`, `-ServiceName csd-mail`, `-Account DOMINIO\svc-csd-mail` (gMSA termina en `$`, sin contraseña; cuenta normal: `Get-Credential`, nunca la contraseña por parámetro de texto): `sc.exe create <ServiceName> binPath= "<Root>\current\Mail.Api.exe" start= delayed-auto obj= <Account>`, `sc.exe description`, `sc.exe failure <ServiceName> reset= 86400 actions= restart/60000/restart/60000/restart/60000`, `sc.exe failureflag <ServiceName> 1`. Idempotente: si existe, solo actualiza `config` y `failure`.
- **`rollback.ps1`** `-Root`, `-ServiceName`, `-Version` (opcional; por defecto `previous.txt`): detiene, re-apunta `current`, arranca y espera `/health/live` igual que `deploy.ps1`. No borra la versión fallida.
- **`protect-secret.ps1`**: pide el texto con `Read-Host -AsSecureString`, lo cifra con `[System.Security.Cryptography.ProtectedData]::Protect(<UTF8>, <UTF8 "csd-mail">, 'LocalMachine')` (`Add-Type -AssemblyName System.Security`) y escribe `dpapi:<base64>`. Se corre **en el servidor** donde va a usarse (DPAPI `LocalMachine` solo descifra en esa máquina).

### Procedimiento (`docs/despliegue.md`)
Documento para futuras publicaciones, en lenguaje de operación, con comandos copiables:
1. **Preparar un servidor** (una vez por servidor): carpetas `D:\csd-mail\{releases,config,attachments,logs,reports}` y permisos (cuenta del servicio: escritura en `attachments`/`logs`, lectura en el resto; `config` solo cuenta y administradores); cuenta de servicio; login SQL de la cuenta y scripts `database/mail/001–004` en la base DataInsight del entorno; DNS interno y firewall (5080 solo red interna, nada publicado a internet); `config\appsettings.Production.json` desde la plantilla + `protect-secret.ps1` para `Smtp:Password`; `install-service.ps1`; agente de Azure DevOps del servidor (cuenta con permiso para detener/arrancar el servicio y escribir en `D:\csd-mail`).
2. **Publicar por pipeline**: correr `azure-pipelines.yml` eligiendo la rama, qué revisar en cada etapa.
3. **Publicar a mano** (si el pipeline no está disponible): `dotnet publish …` + zip + `deploy.ps1` en el servidor.
4. **Volver atrás**: `rollback.ps1` (por pipeline no: siempre en el servidor) y cuándo hacerlo.
5. **Verificar después de publicar**: `/health/live`, `/health/ready` desde una IP permitida, `/metrics`, un correo de prueba, Seq/logs.
6. **Monitoreo**: Prometheus (`deploy/prometheus-scrape.example.yml`), importar el dashboard de Grafana y las **alertas de Grafana** con punto de contacto Teams (decisión del usuario: no se usa Uptime Kuma). Reglas: `up{job="csd-mail"} == 0` por 2 min (servicio caído o `/metrics` inaccesible), `mail_queue_oldest_seconds > 900` (cola atascada), y `sum(increase(mail_failed_total[15m])) / clamp_min(sum(increase(mail_sent_total[15m])) + sum(increase(mail_failed_total[15m])), 1) > 0.1` (SMTP fallando). `Monitoring:AllowedNetworks` con la IP de Prometheus (si corre en el mismo servidor, loopback ya está permitido).
7. **Producción** (pendiente): servidor `WAP-LR1`; agregar la etapa al pipeline, preparar el servidor con el paso 1, y crear la instancia de Grafana/Prometheus en el mismo pool del servicio (hoy no existe en Producción; ES-16).
8. **Primera publicación**: hacer una publicación y una vuelta atrás completas en pruebas antes de dar el servicio por instalado; anotar la fecha en el historial.

### Dashboard (`deploy/grafana/csd-mail-dashboard.json`)
Formato de exportación de Grafana con `__inputs` para el datasource (`${DS_PROMETHEUS}`), `title` `csd-mail`, `uid` `csd-mail`. Paneles (PromQL):
- Enviados por hora y aplicación: `sum by (sourceApp) (increase(mail_sent_total[1h]))`.
- Fallidos por hora y aplicación: `sum by (sourceApp) (increase(mail_failed_total[1h]))`.
- Errores por código (última hora): `sum by (errorCode) (increase(mail_failed_total[1h]))`.
- Cola pendiente: `sum by (priority) (mail_queue_pending)`.
- Correo pendiente más viejo (s): `mail_queue_oldest_seconds`, umbral visual en 900.
- Encolados por hora: `sum by (sourceApp) (increase(mail_enqueued_total[1h]))`.
Verificar con `/metrics` real (en local) los nombres exactos que expone el exporter antes de escribir las consultas; si `mail_send_duration_ms` sale como histograma, agregar el p95 con `histogram_quantile(0.95, sum by (le) (rate(mail_send_duration_ms_bucket[5m])))`.

## ⚠️ Impacto
- **Seguridad — secretos:** el mensaje de error de DPAPI y los scripts nunca imprimen el valor. `appsettings.Production.json` del servidor queda fuera de git (`deploy/` solo tiene el `.example`). Ámbito `LocalMachine`: cualquier proceso de ese servidor puede descifrar; la protección real es el permiso de la carpeta `config` (solo la cuenta del servicio y administradores). Decisión a validar con el usuario.
- **Seguridad — monitoreo:** cerrar `/health/ready` y `/metrics` por IP resuelve el hallazgo de ES-6. `404` en vez de `403` para no confirmar que existen. Si en el futuro se pone un proxy inverso, `RemoteIpAddress` sería la del proxy: habría que configurar `ForwardedHeaders` (anotar en §7; no se hace ahora porque Kestrel atiende directo).
- **Comportamiento existente:** con `Monitoring:AllowedNetworks` vacío (valor por defecto) nada cambia; los tests actuales de `/health/ready` y `/metrics` deben seguir pasando sin tocarlos.
- **`AddDpapiSecrets` antes de todo:** debe ir después de que `CreateBuilder` cargó `appsettings*.json`, user-secrets y variables de entorno, y antes de que cualquier `Add…` lea la configuración. Las opciones (`IOptions<SmtpOptions>`) leen al resolverse, así que basta con que la fuente esté agregada antes de `Build()`.
- **Autocontenido `win-x64`:** el servidor no necesita el runtime de .NET 10, y la vuelta atrás incluye el runtime de esa versión. Pesa más (~100 MB por versión). Decisión a validar con el usuario.
- **Versión `1.0.0`:** `/health/ready` y los logs pasan a mostrar `1.0.0`. Ningún test compara la versión literal (verificar con `grep -rn "0.1.0" Mail.Test`; si alguno lo hace, ajustarlo y anotarlo).
- **Base de datos:** sin migraciones nuevas. Los scripts `database/mail/001–004` los corre el DBA (parte externa).
- **No se puede probar aquí** la instalación, el agente del servidor, Prometheus ni Grafana: quedan como criterios manuales en el servidor de pruebas.
- **Agente de despliegue:** corre en el servidor de pruebas y necesita permiso para detener/arrancar el servicio y escribir en `D:\csd-mail`. No debe tener acceso a otros servidores ni guardar secretos en variables del pipeline.
- **Producción fuera de alcance:** no hay agente, ni Prometheus/Grafana en Producción. Queda documentado en `docs/despliegue.md` §7.

## Restricciones
- No cruzar capas: `Configuration/` no usa otras carpetas de `Mail.Api`; `MonitoringAccess` vive en `Observability/` y no usa `Emails/`, `Controllers/` ni `Http/`.
- Versiones solo en `Directory.Packages.props`.
- Cero advertencias (`TreatWarningsAsErrors`, incluido CA1416).
- Ningún secreto real, nombre de servidor real ni IP real en el repo: valores de ejemplo o `<…>`.
- No modificar archivos fuera de la tabla.

## Aceptación
- [ ] `dotnet build Mail.Services.slnx -c Release` sin advertencias; `dotnet test -c Release` en verde con 0 omitidos (LocalDB disponible, en Windows).
- [ ] `DpapiSecretsTests`:
  - `Protect` + configuración con `Smtp:Password = <protegido>` → `AddDpapiSecrets` → `configuration["Smtp:Password"]` es el texto plano;
  - una clave sin prefijo no cambia;
  - `dpapi:no-es-base64` → `InvalidOperationException` cuyo mensaje contiene `Smtp:Password` y **no** contiene el valor;
  - sin claves `dpapi:` → no agrega fuentes (`configuration.Sources.Count` igual).
- [ ] `MonitoringAccessTests`:
  - lista vacía en Development → `/health/ready` y `/metrics` responden como hoy desde cualquier IP; fuera de Development → solo loopback;
  - lista `["10.0.6.0/24"]`: desde `10.0.6.15` → `/metrics` 200; desde `10.0.7.1` → `/metrics` y `/health/ready` 404 con cuerpo vacío; desde `127.0.0.1` → 200; `/health/live` desde `10.0.7.1` → 200; `/v1/whoami` no se ve afectado;
  - `::ffff:10.0.6.15` → permitido;
  - entrada inválida (`"10.0.6.0/99"`) → el host no arranca (`InvalidOperationException` al primer request o al crear el cliente).
- [ ] Los tests existentes de `HealthReadyTests` y `MetricsTests` pasan sin cambios.
- [ ] `grep -rn "Password\|ApiKey" deploy/` solo encuentra placeholders (`dpapi:<…>`, `""`, comentarios).
- [ ] `azure-pipelines.yml` es YAML válido y la etapa `Build` corre en el agente de build dejando el artefacto `csd-mail` (`.zip` autocontenido con `Mail.Api.exe` + `scripts/`).
- [ ] `docs/despliegue.md` cubre los 8 puntos de *Procedimiento*.
- [ ] El JSON del dashboard es válido (`ConvertFrom-Json` sin error) y sus consultas usan solo métricas que aparecen en `/metrics` de una corrida local.
- [ ] Manual (servidor de **pruebas**): servicio instalado con recuperación; HTTP en `5080` solo desde la red interna; etapa `Pruebas` del pipeline desplegando; una vuelta atrás probada; `/metrics` y `/health/ready` dan 404 desde una IP no permitida; dashboard y alertas importados en el Grafana de pruebas con datos; una alerta de prueba llega a Teams.
- [ ] `servicio-correo.md` en `1.0.0` (historial, §7, §10, §11).

## Links
- [[SPRINT-01]]
- [[ES-6]] ← depende de (health y métricas; hallazgo de `/metrics` anónimo)
- [[ES-1]] ← scripts de base `database/mail/001–004`
- [[ES-16]] ← Prometheus y Grafana en Producción (WAP-LR1)
- [[ES-17]] ← CD avanzado (IaC, IIS, blue-green, staging, rollbacks)
