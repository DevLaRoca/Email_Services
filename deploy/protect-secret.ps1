Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Security

$secure = Read-Host -Prompt 'Texto a cifrar' -AsSecureString
$bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
try {
    $plain = [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr)
    $bytes = [System.Text.Encoding]::UTF8.GetBytes($plain)
    # Debe coincidir con DpapiSecrets.Entropy y DataProtectionScope.LocalMachine de Mail.Api/Configuration/DpapiSecrets.cs
    $entropy = [System.Text.Encoding]::UTF8.GetBytes('csd-mail')
    $protected = [System.Security.Cryptography.ProtectedData]::Protect($bytes, $entropy, 'LocalMachine')
    Write-Output ('dpapi:' + [Convert]::ToBase64String($protected))
}
finally {
    [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr)
}
