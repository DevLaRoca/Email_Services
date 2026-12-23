#Requires -RunAsAdministrator
param(
    [string]$Root = 'D:\mail-services',
    [string]$ServiceName = 'mail-services',
    [int]$Port = 5080,
    [string]$Version
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$releases = Join-Path $Root 'releases'
$current = Join-Path $Root 'current'
if (-not $Version) {
    $previousFile = Join-Path $releases 'previous.txt'
    if (-not (Test-Path $previousFile)) { throw 'No hay version anterior registrada (previous.txt); indique -Version' }
    $Version = (Get-Content $previousFile -Raw).Trim()
}
$target = Join-Path $releases $Version
if (-not (Test-Path $target)) { throw "No existe la version $Version en $releases" }

Write-Host "Deteniendo $ServiceName"
Stop-Service -Name $ServiceName -ErrorAction SilentlyContinue
(Get-Service -Name $ServiceName).WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60))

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
if (-not $ok) { throw "El servicio no respondio /health/live en 60 s tras volver a $Version" }
Write-Host "Version $Version en linea"
