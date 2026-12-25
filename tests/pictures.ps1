<# Draws the pictures in docs\images again, after a change to how things look. Needs no
   controller. Run build.ps1 first: it makes the program that draws them. #>
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot
if (-not (Test-Path "$root\obj\test_panel.exe")) { throw 'Run build.ps1 first.' }
foreach ($p in @{ lights = 'p_0'; controls = 'p_1'; games = 'games'; welcome = 'guide1' }.GetEnumerator()) {
    $env:PANEL_SHOT = $p.Value
    & "$root\obj\test_panel.exe" "$root\docs\images\$($p.Key).png" | Out-Null
}
$env:PANEL_SHOT = $null
$net = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$refs = 'PresentationFramework', 'PresentationCore', 'WindowsBase', 'System.Xaml', 'UIAutomationTypes', 'System.IO.Compression' | ForEach-Object { "/r:$_.dll" }
& "$net\csc.exe" /nologo /platform:x64 "/lib:$net\WPF" $refs "/res:$root\src\panel\MainWindow.xaml,MainWindow.xaml" "/res:$root\src\panel\app.ico,app.ico" `
    "/res:$root\src\panel\ja.txt,ja.txt" /main:MegaJockey.SetupPicture "/out:$root\obj\setup_picture.exe" "$root\src\setup\Setup.cs" "$root\src\panel\Say.cs" "$PSScriptRoot\SetupPicture.cs"
if ($LASTEXITCODE) { throw 'It does not compile.' }
& "$root\obj\setup_picture.exe" "$root\docs\images\setup.png" | Out-Null
Get-ChildItem "$root\docs\images"
