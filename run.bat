@echo off
setlocal
set "DOTNET_ROOT=%LOCALAPPDATA%\Microsoft\dotnet"
set "PATH=%LOCALAPPDATA%\Microsoft\dotnet;%PATH%"
cd /d "%~dp0"

set "EXE=bin\x64\Release\net8.0-windows10.0.19041.0\win-x64\ZapretFK.exe"
if not exist "%EXE%" set "EXE=Release\ZapretFK-Portable\ZapretFK.exe"

if exist "%EXE%" (
    start "" "%EXE%"
) else (
    echo ZapretFK.exe not found. Run build.bat first!
    pause
    exit /b 1
)
