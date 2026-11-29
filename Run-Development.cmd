@echo off
setlocal
cd /d "%~dp0"

set "DOTNET_EXE=%~dp0.projectmem\toolchain\dotnet\dotnet.exe"
if not exist "%DOTNET_EXE%" set "DOTNET_EXE=dotnet"

"%DOTNET_EXE%" run --project "%~dp0src\Desktop\Desktop.csproj" --configuration Debug -- --development
set "EXIT_CODE=%ERRORLEVEL%"

if not "%EXIT_CODE%"=="0" (
    echo.
    echo Development launch failed. Review the build output above.
    pause
)

exit /b %EXIT_CODE%
