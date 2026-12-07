@echo off
setlocal
set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%LOCALAPPDATA%\Microsoft\dotnet\tools;%ProgramFiles(x86)%\Inno Setup 6;%ProgramFiles%\Inno Setup 6;%LOCALAPPDATA%\Programs\Inno Setup 6;%PATH%"
cd /d "%~dp0.."

echo [0/2] Rebuilding Release x64 with latest Winws 2 changes...
call build.bat --no-pause
if errorlevel 1 (
    echo Build failed! Aborting installer packaging.
    pause
    exit /b 1
)

echo.
echo [1/2] Building .EXE Installer (Inno Setup 6)...
where iscc >nul 2>&1
if errorlevel 1 (
    echo Installing Inno Setup 6 via winget...
    winget install --id JRSoftware.InnoSetup -e --accept-source-agreements --accept-package-agreements
)
iscc "Installer\ZapretFK.iss"
if errorlevel 1 echo [WARN] .EXE build failed or Inno Setup 6 needs terminal restart.

echo.
echo [2/2] Building .MSI Installer (WiX Toolset)...
where wix >nul 2>&1
if errorlevel 1 (
    echo Installing WiX Toolset via dotnet tool...
    dotnet tool install --global wix --version 5.*
)
wix build "Installer\ZapretFK.wxs" -arch x64 -o "Release\ZapretFK-v1.5.0-x64.msi"
if errorlevel 1 echo [WARN] .MSI build failed.

echo.
echo Done! Check Release\ folder for .exe, .msi and .zip.
pause
