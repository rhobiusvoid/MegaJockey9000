<#
  Removes everything install.ps1 added. The controller goes back to whichever
  driver it had before, if that is still installed.
#>
#Requires -RunAsAdministrator
param(
    [switch]$Quiet,    # a newer version comes right after this
    [switch]$Settings) # the settings go too
$ErrorActionPreference = 'Stop'
$dest = Join-Path $env:ProgramFiles 'MegaJockey9000'
$subject = 'CN=Mega Jockey 9000 local driver signing'

# Checked first: a program in use cannot be removed, and would leave this half done.
$own = (Get-CimInstance Win32_Service -Filter "Name='MegaJockeySwitch'").ProcessId
function Get-InUse { Get-Process MegaJockeyPanel, mjctl -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$dest\*" -and $_.Id -ne $own } }
if (Get-InUse | Where-Object Name -eq 'MegaJockeyPanel') {
    # It quits by itself when asked, or asks about unsaved changes first.
    Write-Host 'Closing Mega Jockey Panel. If it asks about your changes, answer it.'
    try { $quit = [Threading.EventWaitHandle]::OpenExisting('MegaJockeyPanel.Quit'); [void]$quit.Set(); $quit.Dispose() } catch { }
    for ($i = 0; $i -lt 240 -and (Get-InUse | Where-Object Name -eq 'MegaJockeyPanel'); $i++) { Start-Sleep -Milliseconds 250 }
}
if (Get-InUse) {
    throw 'Close Mega Jockey Panel first (if it is next to the clock, right-click its icon and choose Quit), and any mjctl window. Then try again.'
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
Remove-Item -Recurse -ErrorAction SilentlyContinue 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\MegaJockey9000'
if (-not $Quiet) {
    Remove-ItemProperty -ErrorAction SilentlyContinue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run' 'Mega Jockey Panel'
    if ($Settings) {
        # Not Remove-Item: that wants more rights to HKLM\SOFTWARE than an administrator has.
        $hklm = [Microsoft.Win32.Registry]::LocalMachine
        $hklm.DeleteSubKeyTree('SOFTWARE\MegaJockey9000', $false)
        Remove-Item -Recurse -ErrorAction SilentlyContinue "$env:APPDATA\Mega Jockey Panel"
        # and what each USB port has of its own
        Get-ChildItem 'HKLM:\SYSTEM\CurrentControlSet\Enum\USB\VID_0A7B&PID_D000' -ErrorAction SilentlyContinue | ForEach-Object {
            $hklm.DeleteSubKeyTree("SYSTEM\CurrentControlSet\Enum\USB\VID_0A7B&PID_D000\$($_.PSChildName)\Device Parameters\mj9000", $false)
        }
    }
    Write-Host 'Mega Jockey 9000 driver removed.'
}
