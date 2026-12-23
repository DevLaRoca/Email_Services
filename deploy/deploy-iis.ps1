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
    [int]$Port = 5080,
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

function Restart-Pool {
    if ((Get-WebAppPoolState -Name $AppPoolName).Value -eq 'Started') {
        Restart-WebAppPool -Name $AppPoolName
    }
    else {
        Start-WebAppPool -Name $AppPoolName
    }
}

function Test-Live {
    Add-Type -AssemblyName System.Net.Http
    $deadline = (Get-Date).AddSeconds($HealthTimeoutSeconds)
    while ((Get-Date) -lt $deadline) {
        $client = New-Object System.Net.Http.HttpClient
        $client.Timeout = [TimeSpan]::FromSeconds(5)
        try {
            if ($client.GetAsync("http://localhost:$Port/health/live").GetAwaiter().GetResult().StatusCode -eq 200) {
                return $true
            }
        }
        catch { }
        finally { $client.Dispose() }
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

Write-Host "Apuntando el sitio '$SiteName' a $target"
Set-ItemProperty $sitePath -Name physicalPath -Value $target
Restart-Pool

if (-not (Test-Live)) {
    Write-Host "##vso[task.logissue type=error]La version $Version no respondio /health/live en $HealthTimeoutSeconds s. Volviendo a $previous"
    Set-ItemProperty $sitePath -Name physicalPath -Value $previous
    Restart-Pool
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
