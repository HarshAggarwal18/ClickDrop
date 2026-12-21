<#
  ClickDrop: make the permanent Android signing key (once, on your own PC).

  Android only installs an update over ClickDrop when both are signed with the same key. This script makes
  that key on your PC, saves a backup, and walks you through storing it as two encrypted GitHub secrets, so every
  future release is signed with it. The key never leaves your PC except into GitHub's encrypted secrets.

  Run it in PowerShell:   powershell -ExecutionPolicy Bypass -File tools\make-android-signing-key.ps1
#>
param(
    [string]$OutFolder = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'ClickDrop signing key'),
    [string]$Repository = 'HarshAggarwal18/ClickDrop',
    [switch]$NoPrompt
)
$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force $OutFolder | Out-Null
$keyFile = Join-Path $OutFolder 'clickdrop-android.p12'
$passFile = Join-Path $OutFolder 'password.txt'
if (Test-Path $keyFile) {
    Write-Host "A key already exists in $OutFolder. Keep using that one: a new key would stop updates installing." -ForegroundColor Yellow
    exit 1
}

# A long random password (letters and digits only, so it pastes cleanly).
$alphabet = 'ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnopqrstuvwxyz23456789'.ToCharArray()
$bytes = New-Object byte[] 32
[Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($bytes)
$password = -join ($bytes | ForEach-Object { $alphabet[$_ % $alphabet.Length] })

# RSA 3072 key, valid 40 years (Android never checks the date, but a long life avoids surprises).
$cert = New-SelfSignedCertificate -Subject 'CN=ClickDrop, O=ClickDrop' -FriendlyName 'clickdrop' `
    -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -KeyExportPolicy Exportable `
    -KeyUsage DigitalSignature -Type CodeSigningCert -NotAfter (Get-Date).AddYears(40) `
    -CertStoreLocation 'Cert:\CurrentUser\My'
try {
    $secure = ConvertTo-SecureString $password -AsPlainText -Force
    Export-PfxCertificate -Cert $cert -FilePath $keyFile -Password $secure | Out-Null
} finally {
    # Keep only the file: remove the copy Windows made in your certificate store.
    Remove-Item -Path "Cert:\CurrentUser\My\$($cert.Thumbprint)" -DeleteKey -ErrorAction SilentlyContinue
}
Set-Content -Path $passFile -Value $password -Encoding ascii
$base64 = [Convert]::ToBase64String([IO.File]::ReadAllBytes($keyFile))

Write-Host ''
Write-Host 'Your ClickDrop signing key is ready:' -ForegroundColor Green
Write-Host "  $keyFile"
Write-Host "  $passFile"
Write-Host 'Back up this folder (for example to a USB stick). Anyone with both files could sign an app as ClickDrop,'
Write-Host 'so never upload them anywhere except the two GitHub secrets below, and never into the repository.'
if ($NoPrompt) { exit 0 }

$page = "https://github.com/$Repository/settings/secrets/actions/new"
Write-Host ''
Write-Host 'Now store it in GitHub (two secrets). A browser page opens for each.' -ForegroundColor Cyan
Set-Clipboard -Value $base64
Start-Process $page
Write-Host '1) Name:   CLICKDROP_KEYSTORE_BASE64'
Write-Host '   Secret: press Ctrl+V (the key is on your clipboard), then click "Add secret".'
Read-Host 'Press Enter when done'
Set-Clipboard -Value $password
Start-Process $page
Write-Host '2) Name:   CLICKDROP_KEYSTORE_PASSWORD'
Write-Host '   Secret: press Ctrl+V (the password is on your clipboard), then click "Add secret".'
Read-Host 'Press Enter when done'
Set-Clipboard -Value ' '
Write-Host ''
Write-Host 'Done. The next ClickDrop release is signed with this key. Uninstall ClickDrop on your phone once,' -ForegroundColor Green
Write-Host 'install that release, and from then on every update installs over the old one.' -ForegroundColor Green
