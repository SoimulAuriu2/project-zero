$ErrorActionPreference = 'Stop'
$srcDir = $PSScriptRoot
$outDir = 'D:\Project Zero\Assets\Setup'
New-Item -ItemType Directory -Path $outDir -Force | Out-Null
$outExe = Join-Path $outDir 'ProjectZeroWinPE.exe'
$objDir = Join-Path $srcDir 'obj'
New-Item -ItemType Directory -Path $objDir -Force | Out-Null

$vs = 'C:\Program Files\Microsoft Visual Studio\18\Community'
$vcvars = Join-Path $vs 'VC\Auxiliary\Build\vcvars64.bat'
if (-not (Test-Path $vcvars)) { throw "vcvars64.bat not found at $vcvars" }

$bat = Join-Path $objDir 'compile_winpe.bat'
@"
@echo off
call "$vcvars" >nul 2>&1
if errorlevel 1 exit /b 1
cl.exe /nologo /std:c++20 /O2 /MT /EHsc /DUNICODE /D_UNICODE /Fo"$objDir\\" "$srcDir\main.cpp" "$srcDir\WinPEBackend.cpp" "$srcDir\WinPEUi.cpp" /link /SUBSYSTEM:WINDOWS /OUT:"$outExe" user32.lib gdi32.lib gdiplus.lib comdlg32.lib advapi32.lib shell32.lib ole32.lib
if errorlevel 1 exit /b 1
dumpbin.exe /nologo /dependents "$outExe"
"@ | Set-Content $bat -Encoding ASCII

cmd.exe /c "`"$bat`""
if ($LASTEXITCODE -ne 0) { throw "MSVC compile failed with exit code $LASTEXITCODE" }
Write-Output ("Built: " + $outExe + " (" + [Math]::Round((Get-Item $outExe).Length / 1KB, 1) + " KB)")
