@echo off
cd /d "%~dp0"
where dotnet >nul 2>&1 || (echo Install .NET 10 SDK from https://dotnet.microsoft.com/download/dotnet/10.0 & pause & exit /b 1)
dotnet publish AudioBridge.csproj -c Release -r win-x64 --self-contained true -o publish
if errorlevel 1 (echo Build failed. Copy the error messages for troubleshooting. & pause & exit /b 1)
echo Built: %~dp0publish\AudioBridge.exe
pause
