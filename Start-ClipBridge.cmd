@echo off
setlocal
set "ROOT=%~dp0"
set "CLIPBRIDGE_DLL=%ROOT%src\ClipBridge\bin\Release\net8.0-windows10.0.19041.0\ClipBridge.dll"

if not exist "%CLIPBRIDGE_DLL%" (
    echo Building ClipBridge ^(Release^)...
    dotnet build "%ROOT%src\ClipBridge\ClipBridge.csproj" -c Release -p:UseAppHost=false
    if errorlevel 1 (
        pause
        exit /b 1
    )
)

powershell -NoProfile -WindowStyle Hidden -Command "Start-Process -FilePath 'dotnet' -ArgumentList @('exec', ([char]34 + $env:CLIPBRIDGE_DLL + [char]34)) -WindowStyle Hidden"
