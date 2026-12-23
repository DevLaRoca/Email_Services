#Requires -RunAsAdministrator
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][string]$Version,
    [string]$Root = 'D:\mail-services',
    [string]$ServiceName = 'mail-services',
    [int]$Port = 5080,
    [int]$Keep = 5
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$releases = Join-Path $Root 'releases'
$target = Join-Path $releases $Version
$current = Join-Path $Root 'current'
$config = Join-Path $Root 'config\appsettings.Production.json'
$previousFile = Join-Path $releases 'previous.txt'

if (-not (Test-Path $Package)) { throw "No existe el paquete: $Package" }
if (Test-Path $target) { throw "La version $Version ya existe en $releases" }
if (-not (Test-Path $config)) { throw "Falta $config (ver docs/despliegue.md, preparar un servidor)" }

Write-Host "Descomprimiendo $Version"
Expand-Archive -Path $Package -DestinationPath $target
Copy-Item -Path $config -Destination (Join-Path $target 'appsettings.Production.json') -Force

$previous = $null
if (Test-Path $current) {
    $previous = Split-Path -Leaf (Get-Item $current).Target
    Set-Content -Path $previousFile -Value $previous -Encoding ASCII
}

Write-Host "Deteniendo $ServiceName"
if (Get-Service -Name $ServiceName -ErrorAction SilentlyContinue) {
    Stop-Service -Name $ServiceName -ErrorAction SilentlyContinue
    (Get-Service -Name $ServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))
}

if (Test-Path $current) { (Get-Item $current).Delete() }
New-Item -ItemType Junction -Path $current -Target $target | Out-Null

Write-Host "Arrancando $ServiceName"
Start-Service -Name $ServiceName

$ok = $false
$deadline = (Get-Date).AddSeconds(60)
while ((Get-Date) -lt $deadline -and -not $ok) {
    try {
        Add-Type -AssemblyName System.Net.Http
        $client = New-Object System.Net.Http.HttpClient
        $client.Timeout = [TimeSpan]::FromSeconds(5)
        $ok = ($client.GetAsync("http://localhost:$Port/health/live").GetAwaiter().GetResult().StatusCode -eq 200)
        $client.Dispose()
    }
    catch { Start-Sleep -Seconds 2 }
}
if (-not $ok) {
    throw "El servicio no respondio /health/live en 60 s. Para volver atras: .\rollback.ps1 -Root $Root -ServiceName $ServiceName"
}
Write-Host "Version $Version en linea"

$protect = @($Version)
if ($previous) { $protect += $previous }
Get-ChildItem -Path $releases -Directory |
    Sort-Object LastWriteTime -Descending |
    Select-Object -Skip $Keep |
    Where-Object { $protect -notcontains $_.Name } |
    ForEach-Object { Write-Host "Borrando version vieja $($_.Name)"; Remove-Item -Recurse -Force $_.FullName }
