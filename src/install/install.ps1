<#
  Installs the Mega Jockey 9000 driver. Run from an administrator PowerShell.

  Windows only accepts driver packages signed by a certificate it trusts. This
  script makes a certificate on this PC, signs the packages with it, trusts
  it, and then deletes its private key, so nothing else can ever be signed with
  it. uninstall.ps1 removes the certificate again.
#>
#Requires -RunAsAdministrator
$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:ProgramFiles 'MegaJockey9000'
$subject = 'CN=Mega Jockey 9000 local driver signing'
$joy = 'HKLM:\SYSTEM\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\VID_0A7B&PID_D000'

if (-not [Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Version.Build -lt 17763) {
    throw 'This driver needs 64-bit Windows 10 version 1809 or later.'
}
# A copy already installed goes first, certificate included.
if (Test-Path $dest) { & (Join-Path $PSScriptRoot 'uninstall.ps1') -Quiet }

Write-Host "Copying files to $dest"
New-Item -ItemType Directory -Force $dest | Out-Null
foreach ($f in 'mj9000', 'mj9000raw', 'mj9000pad', 'mjpad', 'mjctl.exe', 'MegaJockeyPanel.exe', 'uninstall.ps1', 'LICENSE') {
    Copy-Item -Recurse -Force (Join-Path $PSScriptRoot $f) $dest
}
$cats = "$dest\mj9000\mj9000.cat", "$dest\mj9000raw\mj9000raw.cat", "$dest\mj9000pad\mj9000pad.cat", "$dest\mjpad\mjpad.cat"

Write-Host 'Signing for this PC'
$cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -CertStoreLocation Cert:\LocalMachine\My `
    -KeyExportPolicy NonExportable -KeyLength 3072 -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(20)
try {
    $public = [Security.Cryptography.X509Certificates.X509Certificate2]::new($cert.RawData)
    foreach ($name in 'Root', 'TrustedPublisher') {
        $store = [Security.Cryptography.X509Certificates.X509Store]::new($name, 'LocalMachine')
        $store.Open('ReadWrite'); $store.Add($public); $store.Close()
    }
    foreach ($cat in $cats) {
        $sig = Set-AuthenticodeSignature -FilePath $cat -Certificate $cert -HashAlgorithm SHA256
        if ($sig.Status -ne 'Valid') { throw "Could not sign ${cat}: $($sig.StatusMessage)" }
    }
} finally {
    Remove-Item "Cert:\LocalMachine\My\$($cert.Thumbprint)" -DeleteKey
}

# Switches modes on the button combo or on request, and restarts the controller
# when a virtual keyboard or gamepad comes or goes.
New-Service -Name MegaJockeySwitch -BinaryPathName "`"$dest\mjctl.exe`" service" -StartupType Automatic -DisplayName 'Mega Jockey 9000 mode switch' `
    -Description 'Switches the Steel Battalion controller between game controller and raw USB mode.' | Out-Null
# The Xbox controller as a device of its own; the service takes this back if it causes trouble.
# Set before the driver comes, which looks at it when it starts.
$param = 'HKLM:\SYSTEM\CurrentControlSet\Services\MegaJockeySwitch\Parameters'
New-Item -Force $param | Out-Null
Set-ItemProperty $param SeparatePad 1 -Type DWord
# Where the driver keeps the settings, whichever USB port the controller is on. The
# process Windows runs it in (local service, user-mode drivers) may write here only.
$shared = 'HKLM:\SOFTWARE\MegaJockey9000\Controller'
if (-not (Test-Path $shared)) { New-Item -Force $shared | Out-Null }
$acl = Get-Acl $shared
foreach ($sid in 'S-1-5-19', 'S-1-5-84-0-0-0-0-0') {
    $acl.SetAccessRule([Security.AccessControl.RegistryAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid), 'ReadKey, SetValue', 'Allow'))
}
Set-Acl $shared $acl

Write-Host 'Adding the driver to Windows'
foreach ($n in 'mj9000raw', 'mjpad', 'mj9000') {
    pnputil.exe /add-driver "$dest\$n\$n.inf" | Out-Host
    if ($LASTEXITCODE) { throw "pnputil could not add $n.inf (exit code $LASTEXITCODE)" }
}
# Only gamepad mode needs this one, so the rest goes on without it.
pnputil.exe /add-driver "$dest\mj9000pad\mj9000pad.inf" | Out-Host
if ($LASTEXITCODE -notin 0, 259) { Write-Warning "Gamepad mode will not be seen as an Xbox controller on this PC (pnputil exit code $LASTEXITCODE)." }
New-Item -Force $joy | Out-Null
Set-ItemProperty $joy OEMName 'Steel Battalion Controller'

$link = (New-Object -ComObject WScript.Shell).CreateShortcut("$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Mega Jockey Panel.lnk")
$link.TargetPath = "$dest\MegaJockeyPanel.exe"
$link.Description = 'Lights and start-up of the Steel Battalion controller'
$link.Save()

& "$dest\mjctl.exe" native
$found = $LASTEXITCODE -eq 0
Start-Service MegaJockeySwitch # only now, so that the two do not install things at the same time
if (-not $found) { Write-Host 'The driver will start when the controller is plugged in.' }
else { Start-Sleep 2; & "$dest\mjctl.exe" status }
Write-Host "Done. Open Mega Jockey Panel from the Start menu to set up the lights. Command line tool: $dest\mjctl.exe"
