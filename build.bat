@echo off
setlocal
set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"
cd /d "%~dp0"

if exist "..\ZapretFK-CLI\bin\winws2.exe" (
    echo [0/2] Syncing winws2 + Lua scripts from ZapretFK-CLI...
    copy /Y "..\ZapretFK-CLI\bin\winws2.exe" "Bundled\bin\" >nul
    if exist "..\ZapretFK-CLI\bin\WinDivert64.sys" copy /Y "..\ZapretFK-CLI\bin\WinDivert64.sys" "Bundled\bin\" >nul
    if exist "..\ZapretFK-CLI\bin\WinDivert.dll" copy /Y "..\ZapretFK-CLI\bin\WinDivert.dll" "Bundled\bin\" >nul
    if exist "..\ZapretFK-CLI\bin\cygwin1.dll" copy /Y "..\ZapretFK-CLI\bin\cygwin1.dll" "Bundled\bin\" >nul
    if not exist "Bundled\lua" mkdir "Bundled\lua"
    xcopy /Y /Q "..\ZapretFK-CLI\lua\*.lua" "Bundled\lua\" >nul
    if exist "..\ZapretFK-CLI\data\flowseal-strategies.json" copy /Y "..\ZapretFK-CLI\data\flowseal-strategies.json" "Bundled\data\" >nul
)

echo [1/2] Building Zapret FK (Release x64)...
dotnet build -c Release -p:Platform=x64
if errorlevel 1 (
    echo Build failed! Make sure ZapretFK.exe is closed.
    if /I not "%~1"=="--no-pause" pause
    exit /b 1
)

echo [2/2] Packaging portable release for GitHub...
powershell -NoProfile -ExecutionPolicy Bypass -Command ^
    "$src = 'bin\x64\Release\net8.0-windows10.0.19041.0\win-x64';" ^
    "$rel = 'Release';" ^
    "$portable = Join-Path $rel 'ZapretFK-Portable';" ^
    "$zip = Join-Path $rel 'ZapretFK-v1.5.0-win-x64.zip';" ^
    "if (Test-Path $portable) { Remove-Item $portable -Recurse -Force };" ^
    "if (Test-Path $zip) { Remove-Item $zip -Force };" ^
    "New-Item -ItemType Directory -Path $portable -Force | Out-Null;" ^
    "Copy-Item \"$src\*\" $portable -Recurse -Force;" ^
    "Get-ChildItem $portable -Filter *.pdb -Recurse | Remove-Item -Force;" ^
    "Compress-Archive -Path \"$portable\*\" -DestinationPath $zip -CompressionLevel Optimal;" ^
    "Write-Host 'Ready:' (Resolve-Path $zip)"

echo.
echo Done! Upload Release\ZapretFK-v1.5.0-win-x64.zip to GitHub Releases.
if /I not "%~1"=="--no-pause" pause
