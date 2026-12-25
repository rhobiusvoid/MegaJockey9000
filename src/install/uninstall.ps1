<#
  Removes everything install.ps1 added. The controller goes back to whichever
  driver it had before, if that is still installed.
#>
#Requires -RunAsAdministrator
param([switch]$Quiet)
$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:ProgramFiles 'MegaJockey9000'
$subject = 'CN=Mega Jockey 9000 local driver signing'

# Checked first: a program in use cannot be removed, and would leave this half done.
$own = (Get-CimInstance Win32_Service -Filter "Name='MegaJockeySwitch'").ProcessId
if (Get-Process MegaJockeyPanel, mjctl -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest\*" -and $_.Id -ne $own }) {
    throw 'Quit Mega Jockey Panel first (right-click its icon next to the clock and choose Quit), and any mjctl window. Then try again.'
}
if (Get-Service MegaJockeySwitch -ErrorAction SilentlyContinue) {
    Stop-Service MegaJockeySwitch
    sc.exe delete MegaJockeySwitch | Out-Null
}

$infs = Get-ChildItem "$env:windir\INF\oem*.inf" | Where-Object {
    Select-String -Quiet -Path $_.FullName -SimpleMatch 'Provider   = "Mega Jockey 9000 Project"'
}
foreach ($inf in $infs) {
    pnputil.exe /delete-driver $inf.Name /uninstall /force | Out-Host
    if ($LASTEXITCODE -notin 0, 3010) { Write-Warning "pnputil could not remove $($inf.Name) (exit code $LASTEXITCODE)" }
}
pnputil.exe /scan-devices | Out-Null

foreach ($name in 'Root', 'TrustedPublisher') {
    Get-ChildItem "Cert:\LocalMachine\$name" | Where-Object Subject -eq $subject | Remove-Item
}
Remove-Item -Recurse -ErrorAction SilentlyContinue `
    'HKLM:\SYSTEM\CurrentControlSet\Control\MediaProperties\PrivateProperties\Joystick\OEM\VID_0A7B&PID_D000'
Remove-Item -ErrorAction SilentlyContinue "$env:ProgramData\Microsoft\Windows\Start Menu\Programs\Mega Jockey Panel.lnk"
if (Test-Path $dest) { Remove-Item -Recurse -Force $dest }
if (-not $Quiet) { Write-Host 'Mega Jockey 9000 driver removed.' }
