# Despliegue y operación de `csd-mail`

Procedimiento para publicar el servicio. Hoy solo se publica en **pruebas** (`WAP-LR2`); Producción queda para después (punto 7). Los valores entre `<…>` se reemplazan por los del entorno.

Resumen: el pipeline `azure-pipelines.yml` compila, prueba y genera un `.zip` autocontenido `win-x64`; el agente del servidor ejecuta `deploy/deploy.ps1`, que descomprime en `D:\csd-mail\releases\<versión>`, cambia la unión `D:\csd-mail\current` y reinicia el servicio.

## 1. Preparar un servidor (una vez por servidor)

1. **Carpetas** (como administrador):
   ```powershell
   'releases','config','logs' | ForEach-Object { New-Item -ItemType Directory -Force -Path "D:\csd-mail\$_" }
   ```
2. **Cuenta de servicio**: una gMSA (`DOMINIO\svc-csd-mail$`, sin contraseña) o una cuenta normal.
3. **Permisos** de la cuenta del servicio: escritura en `logs`; lectura en el resto; `config` solo para la cuenta del servicio y los administradores (ahí viven los secretos cifrados).
   ```powershell
   icacls D:\csd-mail\logs /grant "<cuenta>:(OI)(CI)M"
   icacls D:\csd-mail /grant "<cuenta>:(OI)(CI)RX"
   icacls D:\csd-mail\config /inheritance:r /grant "<cuenta>:(OI)(CI)R" "Administrators:(OI)(CI)F"
   ```
4. **Base de datos**: crear el login de Windows de la cuenta en el SQL Server del entorno, darle acceso a la base `DataInsight` y pedir al DBA que corra `database/mail/001` a `004` (el esquema `mail`).
5. **Solo red interna (sin TLS)**: el servicio escucha HTTP en el puerto `5080` (`Kestrel:Endpoints:Http`). Es interno por decisión: nunca se publica a internet ni sale a internet (SMTP, SQL Server y Seq son internos). Sin TLS, la API key y el contenido de los correos viajan sin cifrar dentro de la red interna.
6. **DNS y firewall**: nombre DNS interno apuntando al servidor; regla de entrada para el puerto `5080` solo desde la red interna; sin regla de NAT ni publicación hacia internet. Salida hacia File Service: si el servidor de csd-mail no está en la subred de ADFS-SERVER, agregar su IP a la regla de firewall del puerto `5090` de ADFS-SERVER.
7. **Configuración**: copiar `deploy/appsettings.Production.example.json` a `D:\csd-mail\config\appsettings.Production.json` y completar los valores. Para `Smtp:Password` (y `Seq:ApiKey` si hace falta), **en ese servidor**:
   ```powershell
   .\protect-secret.ps1
   ```
   Haga lo mismo con `FileService:ApiKey` (o defínala como variable de entorno `FileService__ApiKey` del servicio; es la key nueva de FS-42 paso 7, con `files:read`, `files:write`, `files:check-access`) y complete `FileService:BaseUrl`. En Production la API no arranca sin ambos. Pegar la salida (`dpapi:…`) en el JSON. El cifrado es DPAPI `LocalMachine`: solo se descifra en esa misma máquina, por lo que el valor se genera en cada servidor. Cualquier proceso de esa máquina podría descifrarlo: la protección real es el permiso de la carpeta `config` (solo Administradores y la cuenta del servicio; `icacls <ruta>\config /inheritance:r /grant:r Administrators:F "<cuenta del servicio>:R"`). `TestMode:RedirectTo` debe quedar vacío en Producción. Este archivo nunca va a git.
8. **Instalar el servicio** (después de la primera publicación, para que exista `current\Mail.Api.exe`):
   ```powershell
   .\install-service.ps1 -Root D:\csd-mail -ServiceName csd-mail -Account DOMINIO\svc-csd-mail$
   ```
   Con una cuenta normal pide la contraseña en una ventana (no se pasa por parámetro). El servicio queda con inicio automático retrasado y reinicio automático en los tres primeros fallos.
9. **Agente de Azure DevOps** del servidor (pool `modulos-datainsight`, agente `WAP-LR2`): su cuenta debe poder detener y arrancar el servicio y escribir en `D:\csd-mail`. No guardar secretos en variables del pipeline.
10. **Agente de build** (`CTOSCANO-LAP`, pool `rhroulette-build`): debe correr con la cuenta del desarrollador (no como `NETWORK SERVICE`) para ver LocalDB, que usan las pruebas. Si LocalDB no está disponible el pipeline falla antes de las pruebas.
11. En Azure DevOps, crear el entorno `csd-mail-pruebas` (se le pueden poner aprobaciones).
12. **Versión 1.3.0**: correr `database/mail/007_adjuntos_solo_file_service.sql` en `DataInsight` **antes** de publicarla (cancela los correos pendientes con adjunto en disco y borra esas filas). La carpeta `D:\csd-mail\attachments` de versiones anteriores ya no se usa: se puede borrar después de verificar la publicación.

Como el servicio se instala apuntando a `current`, la primera vez se hace así: publicar (pipeline o a mano, punto 2 o 3; el arranque y la espera de `/health/live` fallarán porque el servicio aún no existe), correr `install-service.ps1` y arrancar el servicio.

## 2. Publicar por pipeline

1. En Azure DevOps, ejecutar `azure-pipelines.yml` a mano (`Run pipeline`) eligiendo la **rama**. Los parámetros por defecto son los agentes de build y de pruebas.
2. Etapa **Build**: debe terminar en verde (compilación, LocalDB, pruebas, publicación, documentación; el agente de build necesita Node.js 22 o superior) y dejar el artefacto `csd-mail` (`package\csd-mail-<versión>.zip` y `scripts\`). La versión es `<VersionPrefix>-b<BuildId>`, por ejemplo `1.0.0-b123`.
3. Etapa **Pruebas**: aprobar si el entorno lo pide. El paso *Desplegar* corre `deploy.ps1` y termina cuando `/health/live` responde. Si falla, la salida indica el motivo; el pipeline **no** vuelve atrás solo (punto 4).

## 3. Publicar a mano

Si el pipeline no está disponible. En el equipo de desarrollo (la documentación requiere Node.js 22 o superior):
```powershell
dotnet publish Mail.Api/Mail.Api.csproj -c Release -r win-x64 --self-contained true -o publish\app
cd docs-site; npm ci; npm run build; cd ..
Copy-Item -Recurse docs-site\dist publish\app\docs-site
Compress-Archive -Path publish\app\* -DestinationPath csd-mail-<versión>.zip
```
Copiar el `.zip` y `deploy\*.ps1` al servidor y, como administrador:
```powershell
.\deploy.ps1 -Package .\csd-mail-<versión>.zip -Version <versión> -Root D:\csd-mail -ServiceName csd-mail
```
`deploy.ps1` falla si la versión ya existe o si falta `config\appsettings.Production.json`. Conserva las últimas 5 versiones (`-Keep`), sin borrar la actual ni la anterior.

## 4. Volver atrás

Siempre en el servidor, como administrador (no hay vuelta atrás por pipeline):
```powershell
.\rollback.ps1 -Root D:\csd-mail -ServiceName csd-mail
```
Vuelve a la versión anotada en `releases\previous.txt`; con `-Version <versión>` vuelve a otra. No borra la versión fallida. Cuándo hacerlo: `deploy.ps1` no logra que `/health/live` responda, o después de publicar `/health/ready` o los correos fallan y no se resuelve rápido.

## 5. Verificar después de publicar

1. `/health/live` responde 200: `Invoke-WebRequest http://<nombre DNS>:5080/health/live`.
2. `/health/ready` desde una IP permitida (`Monitoring:AllowedNetworks`, o el propio servidor): `database`, `smtp` y `queue` en `Healthy` y la versión esperada. Desde una IP no permitida responde `404`.
3. `/metrics` desde Prometheus (o el servidor): aparecen `mail_enqueued_total`, `mail_queue_pending`, etc.
4. Enviar un correo de prueba (`POST /v1/emails`) y confirmar que llega a la dirección de `TestMode:RedirectTo` si está configurada.
5. Revisar Seq y `D:\csd-mail\logs`: sin errores desde el arranque.
6. Abrir `http://<servidor>:5080/docs/`: debe mostrar la documentación técnica.

## 6. Monitoreo

- Prometheus: usar `deploy/prometheus-scrape.example.yml` (job `csd-mail`, HTTP al puerto `5080`, cada 30 s). Poner la IP de Prometheus en `Monitoring:AllowedNetworks` (si corre en el mismo servidor, el loopback ya está permitido). Con la lista vacía, fuera de Development, `/metrics` y `/health/ready` solo responden desde el propio servidor. El filtro usa la IP de la conexión: Kestrel va expuesto directo, sin proxy inverso delante (un proxy haría que todo llegue como loopback; se resuelve en ES-17).
- Grafana: importar `deploy/grafana/csd-mail-dashboard.json` y elegir el datasource de Prometheus.
- **Alertas de Grafana** con punto de contacto Teams (no se usa Uptime Kuma):
  - Servicio caído o `/metrics` inaccesible: `up{job="csd-mail"} == 0` durante 2 minutos.
  - Cola atascada: `mail_queue_oldest_seconds > 900`.
  - SMTP fallando: `sum(increase(mail_failed_total[15m])) / clamp_min(sum(increase(mail_sent_total[15m])) + sum(increase(mail_failed_total[15m])), 1) > 0.1`.

## 7. Producción (pendiente)

Servidor `WAP-LR1` (mismo pool `modulos-datainsight`). Para habilitarla:
1. Preparar el servidor con el punto 1 (los secretos DPAPI se generan en ese servidor).
2. Agregar al pipeline una etapa `Produccion` con `dependsOn: Pruebas`, un job `deployment` con `environment: csd-mail-produccion` (con aprobación en Azure DevOps) y `pool` con `demands: Agent.Name -equals WAP-LR1`, igual que la etapa `Pruebas`.
3. Crear la instancia de Grafana y Prometheus de Producción (hoy no existe; issue ES-16).

Infraestructura como código, IIS, blue-green y vueltas atrás automáticas quedan para ES-17.

## 8. Primera publicación

Antes de dar el servicio por instalado: hacer en pruebas una publicación y una vuelta atrás completas, y anotar la fecha en el historial de `docs/servicio-correo.md` §12.

| Fecha | Entorno | Versión | Notas |
|---|---|---|---|
| | | | |

## 9. Varias instancias

El código ya soporta 2 o más nodos detrás de un balanceador interno; con un solo nodo todo funciona igual. Para activarlo:
1. Correr `database/mail/005_indice_intentos.sql` en `DataInsight` (lo corre el desarrollador): crea el índice que usa el límite global de envío.
2. Sin carpeta compartida: csd-mail ya no guarda archivos (los adjuntos van a File Service).
3. El mismo `Sending:MaxPerMinute` en todos los nodos: el límite es global (se cuenta en SQL), no se suma por nodo.
4. `ReverseProxy:KnownProxies` (o `KnownNetworks`) con la IP del balanceador, para que la restricción por IP, el rate limit y los logs vean la IP real del cliente. `RateLimit:PerIpPerMinute` sigue siendo por instancia.
5. El balanceador chequea `/health/live`, no `/health/ready`: un SMTP caído no debe sacar nodos, la API sigue encolando.
6. Prometheus raspa **cada nodo** directo (no por el balanceador) y su IP va en `Monitoring:AllowedNetworks` de cada nodo. Los paneles de cola del dashboard usan `max` porque cada instancia reporta la misma cola.
7. La retención corre en una sola instancia a la vez (candado en SQL); las demás saltan la corrida.
8. Si hay un proxy inverso en el mismo servidor, su IP (loopback) debe ir en `ReverseProxy:KnownProxies`; si no, todo lo que reenvíe llega como loopback y pasa la restricción de `/metrics` y `/health/ready`.
9. El firewall del puerto `5080` se abre solo a la red interna (el servicio va en HTTP sin TLS, las API keys viajan en claro) y `appsettings.Production.json` debe tener ACL restringida a administradores y la cuenta del servicio (los valores `dpapi:` los descifra cualquier proceso local).
