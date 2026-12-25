@echo off
setlocal
cd /d "%~dp0"
dotnet build Babel\Babel.csproj -c Release
if errorlevel 1 (
    echo Build failed.
    exit /b 1
)
echo.
echo Build succeeded! Output is in:
echo   %~dp0Babel\bin\Release\
echo.
echo To load in FFXIV: Dalamud Settings ^> Experimental ^> Dev Plugin Locations ^> add the folder above.
endlocal
