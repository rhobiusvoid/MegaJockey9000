<#
  Builds and tests everything into .\package. Needs only the MSVC x64 compiler
  (VS 2022 Build Tools); the Windows SDK and WDK come from NuGet into .\.tools.
#>
param([string]$Version = '0.8.3')
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$tools = Join-Path $root '.tools'
$obj = Join-Path $root 'obj'
$pkg = Join-Path $root 'package'
$kit = '10.0.28000.3231'; $sdk = '10.0.28000.0'; $umdf = '2.25'

function Invoke-Tool([string]$Exe, [string[]]$Arguments) {
    & $Exe @Arguments | Out-Host
    if ($LASTEXITCODE) { throw "$(Split-Path $Exe -Leaf) failed with exit code $LASTEXITCODE" }
}

# --- Kits -------------------------------------------------------------------
Add-Type -AssemblyName System.IO.Compression.FileSystem
foreach ($p in 'microsoft.windows.wdk.x64', 'microsoft.windows.sdk.cpp', 'microsoft.windows.sdk.cpp.x64') {
    $dir = Join-Path $tools $p
    if (Test-Path (Join-Path $dir 'c')) { continue }
    Write-Host "Fetching $p $kit"
    New-Item -ItemType Directory -Force $tools | Out-Null
    $ProgressPreference = 'SilentlyContinue'
    Invoke-WebRequest "https://api.nuget.org/v3-flatcontainer/$p/$kit/$p.$kit.nupkg" -OutFile "$dir.nupkg" -UseBasicParsing
    [IO.Compression.ZipFile]::ExtractToDirectory("$dir.nupkg", $dir)
}
$wdk = "$tools\microsoft.windows.wdk.x64\c"; $inc = "$tools\microsoft.windows.sdk.cpp\c\Include\$sdk"; $lib = "$tools\microsoft.windows.sdk.cpp.x64\c"

$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
if (-not (Test-Path $vswhere)) { throw 'Install Visual Studio 2022 Build Tools with the C++ x64 compiler.' }
$vs = & $vswhere -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath
if (-not $vs) { throw 'The C++ x64 compiler component is missing from Visual Studio Build Tools.' }
$msvc = Get-ChildItem "$vs\VC\Tools\MSVC" | Sort-Object { [version]$_.Name } | Select-Object -Last 1 -ExpandProperty FullName
$cl = "$msvc\bin\Hostx64\x64\cl.exe"
$env:INCLUDE = "$msvc\include;$inc\ucrt;$inc\shared;$inc\um"
$env:LIB = "$msvc\lib\x64;$lib\ucrt\x64;$lib\um\x64"
$env:PATH = "$msvc\bin\Hostx64\x64;$env:PATH"

foreach ($d in $obj, $pkg) { if (Test-Path $d) { Remove-Item -Recurse -Force $d }; New-Item -ItemType Directory $d | Out-Null }
$common = '/nologo', '/W4', '/WX', '/O2', '/MT', '/Zi', '/GS', '/guard:cf', '/D_WIN32_WINNT=0x0A00', '/DUNICODE', '/D_UNICODE', "/Fo$obj\", "/Fd$obj\"
$link = '/link', '/PDBALTPATH:%_PDB%', '/DYNAMICBASE', '/NXCOMPAT', '/guard:cf', '/DEBUG', '/OPT:REF', '/OPT:ICF', '/INCREMENTAL:NO'

# --- Tests ------------------------------------------------------------------
Invoke-Tool $cl ($common + '/wd4127', '/wd4244', "$root\tests\test_sbc.c", "$root\src\core\sbc.c", "/Fe$obj\test_sbc.exe")
Invoke-Tool $cl ($common + '/wd4127', '/wd4244', "$root\tests\fuzz_sbc.c", "$root\src\core\sbc.c", "/Fe$obj\fuzz_sbc.exe")
$fuzz = Start-Process "$obj\fuzz_sbc.exe" 5 -NoNewWindow -PassThru; $null = $fuzz.Handle # its result is looked at below
Invoke-Tool "$obj\test_sbc.exe" @()

# --- Driver -----------------------------------------------------------------
$parts = $umdf.Split('.')
Invoke-Tool $cl ($common + '/LD', '/wd4201', '/wd4324', '/DUMDF_DRIVER', "/DUMDF_VERSION_MAJOR=$($parts[0])", "/DUMDF_VERSION_MINOR=$($parts[1])",
    "/I$wdk\Include\wdf\umdf\$umdf", "/I$wdk\Include\$sdk\km", "/I$wdk\Include\$sdk\shared", "$root\src\driver\driver.c", "$root\src\core\sbc.c", "/Fe$pkg\mj9000.dll" +
    $link + "/PDB:$obj\mj9000.pdb", "/IMPLIB:$obj\mj9000.lib", "$wdk\Lib\wdf\umdf\x64\$umdf\WdfDriverStubUm.lib", 'ntdll.lib', 'kernel32.lib', 'advapi32.lib')

# The Xbox controller, a small driver of its own.
Invoke-Tool $cl ($common + '/LD', '/wd4201', '/wd4324', '/DUMDF_DRIVER', "/DUMDF_VERSION_MAJOR=$($parts[0])", "/DUMDF_VERSION_MINOR=$($parts[1])",
    "/I$wdk\Include\wdf\umdf\$umdf", "/I$wdk\Include\$sdk\km", "/I$wdk\Include\$sdk\shared", "$root\src\driver\pad.c", "$root\src\core\sbc.c", "/Fe$pkg\mjpad.dll" +
    $link + "/PDB:$obj\mjpad.pdb", "/IMPLIB:$obj\mjpad.lib", "$wdk\Lib\wdf\umdf\x64\$umdf\WdfDriverStubUm.lib", 'ntdll.lib', 'kernel32.lib')

# --- Control tool -----------------------------------------------------------
Invoke-Tool $cl ($common + "$root\src\mjctl\mjctl.c", "$root\src\mjctl\vpad.c", "$root\src\core\sbc.c", "/Fe$pkg\mjctl.exe" +
    $link + "/PDB:$obj\mjctl.pdb", 'setupapi.lib', 'newdev.lib', 'hid.lib', 'advapi32.lib', 'cfgmgr32.lib', 'winusb.lib', 'swdevice.lib')

# --- Panel program ------------------------------------------------------------
# Built with the C# compiler that is part of Windows, for the .NET that is too.
$net = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$csc = '/nologo', '/optimize+', '/warnaserror+', '/platform:x64', "/lib:$net\WPF", '/r:PresentationFramework.dll', '/r:PresentationCore.dll',
    '/r:WindowsBase.dll', '/r:System.Xaml.dll', '/r:System.Web.Extensions.dll', '/r:System.Management.dll', '/r:System.ServiceProcess.dll', '/r:System.Printing.dll', '/r:ReachFramework.dll', '/r:UIAutomationTypes.dll', '/r:System.Windows.Forms.dll', '/r:System.Drawing.dll',
    "/res:$root\src\panel\MainWindow.xaml,MainWindow.xaml", "/res:$root\src\panel\app.ico,app.ico", "/res:$root\src\panel\ja.txt,ja.txt"
$panel = 'Lights', 'Controls', 'Link', 'MainWindow', 'ControlsPage', 'Pictures', 'Calibration', 'TestPage', 'Report', 'Extras', 'ShowPage', 'GamesPage', 'OnlyOne', 'Say', 'SettingsPage', 'Guide', 'Access' | ForEach-Object { "$root\src\panel\$_.cs" }
Invoke-Tool "$net\csc.exe" ($csc + '/target:exe', "/out:$obj\test_panel.exe", '/main:MegaJockey.PanelTests' + $panel + "$root\tests\PanelTests.cs")
Invoke-Tool "$obj\test_panel.exe" @()
$fuzz.WaitForExit(); if ($fuzz.ExitCode) { throw "fuzz_sbc.exe failed with exit code $($fuzz.ExitCode)" }
"[assembly: System.Reflection.AssemblyVersion(`"$Version.0`")]`n[assembly: System.Reflection.AssemblyTitle(`"Mega Jockey Panel`")]" | Out-File -Encoding utf8 "$obj\version.cs"
Invoke-Tool "$net\csc.exe" ($csc + '/target:winexe', "/win32icon:$root\src\panel\app.ico", "/win32manifest:$root\src\panel\app.manifest",
    "/out:$pkg\MegaJockeyPanel.exe" + $panel + "$obj\version.cs")

# --- Package ----------------------------------------------------------------
# Native outranks raw when Windows picks a driver itself, so it is dated later.
$today = Get-Date
$stamp = @{ 'mj9000' = $today; 'mjpad' = $today; 'mj9000pad' = $today; 'mj9000raw' = $today.AddYears(-1) }
foreach ($n in $stamp.Keys) {
    $date = $stamp[$n].ToString('MM/dd/yyyy', [Globalization.CultureInfo]::InvariantCulture)
    $text = (Get-Content -Raw "$root\src\driver\$n.inf") -replace '(?m)^DriverVer\s*=.*?$', "DriverVer   = $date,$Version.0"
    $dir = New-Item -ItemType Directory "$pkg\$n"
    [IO.File]::WriteAllText("$dir\$n.inf", ($text -replace "`r?`n", "`r`n"), [Text.Encoding]::ASCII)
}
Move-Item "$pkg\mj9000.dll" "$pkg\mj9000\"
Move-Item "$pkg\mjpad.dll" "$pkg\mjpad\"
foreach ($n in $stamp.Keys) {
    Invoke-Tool "$wdk\tools\$sdk\x64\infverif.exe" @('/v', "$pkg\$n\$n.inf")
    Invoke-Tool "$wdk\bin\$sdk\x86\Inf2Cat.exe" @("/driver:$pkg\$n", '/os:10_X64,10_RS5_X64,10_VB_X64,10_CO_X64,10_NI_X64', '/uselocaltime')
}
Copy-Item "$root\src\install\*.ps1", "$root\LICENSE" $pkg
New-Item -ItemType Directory "$pkg\kit" | Out-Null
Copy-Item "$root\kit\*" $pkg\kit -Include *.py, *.h, *.c, *.md
Write-Host "Package ready: $pkg"

# --- One file ---------------------------------------------------------------
Add-Type -AssemblyName System.IO.Compression.FileSystem
Remove-Item "$obj\package.zip" -ErrorAction SilentlyContinue
[IO.Compression.ZipFile]::CreateFromDirectory($pkg, "$obj\package.zip")
$out = New-Item -ItemType Directory -Force "$root\release"
(Get-Content "$obj\version.cs" -Raw) -replace 'Mega Jockey Panel', 'Mega Jockey 9000 setup' | Out-File -Encoding utf8 "$obj\setup_version.cs"
Invoke-Tool "$net\csc.exe" ($csc + '/target:winexe', '/r:System.IO.Compression.dll', "/res:$obj\package.zip,package.zip", "/win32icon:$root\src\panel\app.ico", "/win32manifest:$root\src\setup\setup.manifest",
    "/out:$out\MegaJockey9000-Setup-$Version.exe", "$root\src\setup\Setup.cs", "$root\src\panel\Say.cs", "$obj\setup_version.cs")
Write-Host "Setup ready: $out\MegaJockey9000-Setup-$Version.exe"
