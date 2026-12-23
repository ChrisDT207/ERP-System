@echo off
rem Builds ERP.exe and the "app" folder it runs. Run it again after changing the code.
setlocal
cd /d "%~dp0"
if exist app rmdir /s /q app
if exist app (
    echo Close ERP first, then run this again.
    goto failed
)
dotnet publish src\Erp.Web -c Release -r win-x64 --self-contained false -o app || goto failed
dotnet publish src\Erp.Launcher -c Release -o . || goto failed
echo.
echo Done. Double-click ERP.exe to start.
if not defined CI pause
exit /b 0

:failed
echo.
echo The build failed.
if not defined CI pause
exit /b 1
