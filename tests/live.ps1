<#
  Tests the installed driver on the real controller. Administrator, because the service is
  stopped and killed on the way. Close Mega Jockey Panel, Steelbound and xemu first.

    powershell -ExecutionPolicy Bypass -File tests\live.ps1            everything, two minutes
    powershell -ExecutionPolicy Bypass -File tests\live.ps1 aim        only one of aim, pad, share
#>
param([ValidateSet('aim', 'pad', 'share')][string[]]$Which = ('aim', 'share', 'pad'))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
$obj = "$root\obj"; New-Item -ItemType Directory -Force $obj | Out-Null
$mjctl = 'C:\Program Files\MegaJockey9000\mjctl.exe'
if (Get-Process | Where-Object { $_.ProcessName -match 'MegaJockeyPanel|steelbound|sb_ldr|xemu' }) { throw 'Close Mega Jockey Panel, Steelbound and xemu first.' }

$net = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$refs = 'PresentationFramework', 'PresentationCore', 'WindowsBase', 'System.Xaml', 'System.Web.Extensions', 'System.Management', 'System.ServiceProcess',
    'System.Printing', 'ReachFramework', 'UIAutomationTypes', 'System.Windows.Forms', 'System.Drawing' | ForEach-Object { "/r:$_.dll" }
& "$net\csc.exe" /nologo /platform:x64 /nowarn:0649 "/lib:$net\WPF" $refs "/res:$root\src\panel\MainWindow.xaml,MainWindow.xaml" "/res:$root\src\panel\app.ico,app.ico" `
    "/res:$root\src\panel\ja.txt,ja.txt" /main:MegaJockey.LiveTests "/out:$obj\live.exe" "$root\src\panel\*.cs" "$PSScriptRoot\LiveTests.cs"
if ($LASTEXITCODE) { throw 'It does not compile.' }
Copy-Item "$obj\live.exe" "$obj\live_sbc.exe" -Force # by this name the service takes it for a program like Steelbound

function Get-Saved { (Get-ItemProperty 'HKLM:\SOFTWARE\MegaJockey9000\Controller').PSObject.Properties | Where-Object { $_.Value -is [byte[]] } | ForEach-Object { "$($_.Name)=$([BitConverter]::ToString($_.Value))" } }
$before = @(Get-Saved)
$bad = 0
foreach ($w in $Which) {
    "--- $w"
    if ($w -eq 'share') {
        & $mjctl raw | Out-Null; Start-Sleep 2
        & "$obj\live.exe" share; $bad += $LASTEXITCODE
        & "$obj\live_sbc.exe" share; $bad += $LASTEXITCODE
        & $mjctl native | Out-Null; Start-Sleep 3
    } else { & "$obj\live.exe" $w; $bad += $LASTEXITCODE }
}
if (-not $before) { 'nothing had been saved before, so there is nothing to compare' }
elseif (Compare-Object $before @(Get-Saved)) { 'FAIL  the saved settings changed'; $bad++ } else { 'ok    the saved settings are as before' }
"$bad failed in all"
exit $bad
