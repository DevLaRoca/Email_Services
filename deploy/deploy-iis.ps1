#Requires -RunAsAdministrator
<#
    Publica una versión en IIS: descomprime el paquete en releases\<versión>, apunta el sitio a esa carpeta,
    reinicia el pool y espera /health/live. Si la versión nueva no responde, vuelve a la anterior.
    El sitio, el pool y sus variables de entorno se crean a mano una vez (docs/despliegue.md, punto 1): este
    script no los crea ni toca la configuración.
#>
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Version,
    [string]$Root = 'D:\mail-services',
    [string]$SiteName = 'mail-services',
    [string]$AppPoolName = 'mail-services',
    [int]$Keep = 5,
    [int]$HealthTimeoutSeconds = 90
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Import-Module WebAdministration

$releases = Join-Path $Root 'releases'
$target = Join-Path $releases $Version
$sitePath = "IIS:\Sites\$SiteName"
$poolPath = "IIS:\AppPools\$AppPoolName"

if (-not (Test-Path $Package)) { throw "No existe el paquete: $Package" }
if (-not (Test-Path $sitePath)) { throw "No existe el sitio '$SiteName' en IIS (ver docs/despliegue.md, punto 1.9)" }
if (-not (Test-Path $poolPath)) { throw "No existe el pool '$AppPoolName' en IIS (ver docs/despliegue.md, punto 1.4)" }
$sitePool = (Get-Item $sitePath).applicationPool
if ($sitePool -ne $AppPoolName) { throw "El sitio '$SiteName' usa el pool '$sitePool', no '$AppPoolName'" }
if (Test-Path $target) { throw "La version $Version ya existe en $releases" }

# /health/live se prueba contra el enlace http real del sitio (IP, puerto y nombre de host), como un cliente:
# con nombre de host, IIS responde 400 "Invalid Hostname" a cualquier pedido que no lo traiga.
$binding = Get-WebBinding -Name $SiteName -Protocol http | Select-Object -First 1
if (-not $binding) { throw "El sitio '$SiteName' no tiene enlace http (ver docs/despliegue.md, punto 1.9)" }
if ($binding.bindingInformation -notmatch '^(?<ip>.*):(?<port>\d+):(?<host>[^:]*)$') {
    throw "Enlace del sitio no reconocido: $($binding.bindingInformation)"
}
$bindIp = $Matches.ip
$bindPort = $Matches.port
$bindHost = $Matches.host
$connectIp = if ($bindIp -in @('', '*')) { '127.0.0.1' } elseif ($bindIp -match ':' -and $bindIp -notmatch '^\[') { "[$bindIp]" } else { $bindIp }
$healthUrl = "http://${connectIp}:$bindPort/health/live"
$hostHeader = if ($bindHost) { "${bindHost}:$bindPort" } else { $null }
Write-Host "Enlace del sitio: $($binding.bindingInformation) -> se prueba $healthUrl$(if ($hostHeader) { " (Host: $hostHeader)" })"

Add-Type -AssemblyName System.Net.Http

# Devuelve @{ Status = <codigo o 0>; Body = <texto o mensaje de error> }
function Invoke-Health {
    $client = New-Object System.Net.Http.HttpClient
    $client.Timeout = [TimeSpan]::FromSeconds(5)
    $request = New-Object System.Net.Http.HttpRequestMessage([System.Net.Http.HttpMethod]::Get, $healthUrl)
    if ($hostHeader) { $request.Headers.Host = $hostHeader }
    try {
        $response = $client.SendAsync($request).GetAwaiter().GetResult()
        $body = $response.Content.ReadAsStringAsync().GetAwaiter().GetResult()
        return @{ Status = [int]$response.StatusCode; Body = $body }
    }
    catch {
        $inner = $_.Exception
        while ($inner.InnerException) { $inner = $inner.InnerException }
        return @{ Status = 0; Body = $inner.Message }
    }
    finally {
        $request.Dispose()
        $client.Dispose()
    }
}

function Restart-Pool {
    if ((Get-WebAppPoolState -Name $AppPoolName).Value -eq 'Started') {
        Restart-WebAppPool -Name $AppPoolName
    }
    else {
        Start-WebAppPool -Name $AppPoolName
    }
}

# Muestra por que no arranco: la respuesta de /health/live y los eventos de arranque del Visor de eventos.
function Write-StartupDiagnostics([datetime]$Since) {
    Write-Host '--- Respuesta de /health/live ---'
    $r = Invoke-Health
    Write-Host "HTTP $($r.Status)"
    $text = [string]$r.Body
    if ($text.Length -gt 500) { $text = $text.Substring(0, 500) }
    Write-Host $text
    Write-Host '--- Visor de eventos (Aplicacion) desde la publicacion ---'
    $events = Get-WinEvent -FilterHashtable @{ LogName = 'Application'; StartTime = $Since } -ErrorAction SilentlyContinue |
        Where-Object { $_.ProviderName -match 'AspNetCore|\.NET Runtime|Application Error|WAS' } |
        Select-Object -First 6
    if (-not $events) { Write-Host 'Sin eventos de ASP.NET Core: revisar que el pool este iniciado y el Hosting Bundle instalado.' }
    foreach ($e in $events) {
        Write-Host "[$($e.TimeCreated.ToString('HH:mm:ss'))] $($e.ProviderName)"
        Write-Host ($e.Message -split "`n" | Select-Object -First 25 | Out-String)
    }
}

function Test-Live {
    $deadline = (Get-Date).AddSeconds($HealthTimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        if ((Invoke-Health).Status -eq 200) { return $true }
        Start-Sleep -Seconds 2
    }
    return $false
}

Write-Host "Descomprimiendo $Version en $target"
New-Item -ItemType Directory -Force -Path $releases | Out-Null
Expand-Archive -Path $Package -DestinationPath $target
if (-not (Test-Path (Join-Path $target 'web.config'))) { throw "El paquete no trae web.config: no es una publicacion para IIS" }

$previous = (Get-Item $sitePath).physicalPath
Write-Host "Version anterior: $previous"
Set-Content -Path (Join-Path $releases 'previous.txt') -Value $previous -Encoding ASCII

$deployStart = Get-Date
Write-Host "Apuntando el sitio '$SiteName' a $target"
Set-ItemProperty $sitePath -Name physicalPath -Value $target
Restart-Pool

if (-not (Test-Live)) {
    Write-StartupDiagnostics -Since $deployStart
    Write-Host "##vso[task.logissue type=error]La version $Version no respondio /health/live en $HealthTimeoutSeconds s. Volviendo a $previous"
    Set-ItemProperty $sitePath -Name physicalPath -Value $previous
    Restart-Pool
    if (-not (Test-Path (Join-Path $previous 'web.config'))) {
        throw "Despliegue fallido. El sitio volvio a $previous, que no tiene una version publicada (primera publicacion). Ver el diagnostico de arriba."
    }
    if (Test-Live) {
        throw "Despliegue fallido: se volvio a la version anterior ($previous). Revisar el Visor de eventos (origen 'IIS AspNetCore Module V2')."
    }
    throw "Despliegue fallido y la version anterior ($previous) tampoco responde. Revisar el Visor de eventos y el pool '$AppPoolName'."
}
Write-Host "Version $Version en linea"

$protect = @($Version, (Split-Path -Leaf $previous))
Get-ChildItem -Path $releases -Directory |
    Sort-Object LastWriteTime -Descending |
    Select-Object -Skip $Keep |
    Where-Object { $protect -notcontains $_.Name } |
    ForEach-Object { Write-Host "Borrando version vieja $($_.Name)"; Remove-Item -Recurse -Force $_.FullName }
