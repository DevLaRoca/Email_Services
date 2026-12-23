#Requires -RunAsAdministrator
param(
    [string]$Root = 'D:\mail-services',
    [string]$ServiceName = 'mail-services',
    [string]$Account = 'DOMINIO\svc-mail-services'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$binPath = Join-Path $Root 'current\Mail.Api.exe'
$exists = [bool](Get-Service -Name $ServiceName -ErrorAction SilentlyContinue)

if (-not $exists) {
    if ($Account.EndsWith('$')) {
        sc.exe create $ServiceName binPath= "`"$binPath`"" start= delayed-auto obj= $Account
    }
    else {
        # New-Service recibe la credencial como PSCredential: la contrasena nunca pasa a texto plano ni a la linea de comandos.
        $credential = Get-Credential -UserName $Account -Message "Cuenta del servicio $ServiceName"
        New-Service -Name $ServiceName -BinaryPathName "`"$binPath`"" -StartupType Automatic -Credential $credential | Out-Null
        sc.exe config $ServiceName start= delayed-auto
    }
    if ($LASTEXITCODE -ne 0) { throw "sc.exe create fallo con codigo $LASTEXITCODE" }
    sc.exe description $ServiceName "mail-services: servicio de correo"
}
else {
    Write-Host "El servicio $ServiceName ya existe: solo se actualiza la recuperacion"
}

sc.exe failure $ServiceName reset= 86400 actions= restart/60000/restart/60000/restart/60000
if ($LASTEXITCODE -ne 0) { throw "sc.exe failure fallo con codigo $LASTEXITCODE" }
sc.exe failureflag $ServiceName 1
if ($LASTEXITCODE -ne 0) { throw "sc.exe failureflag fallo con codigo $LASTEXITCODE" }
Write-Host "Servicio $ServiceName listo"
