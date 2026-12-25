@echo off
setlocal
cd /d "%~dp0"
dotnet build Babel\Babel.csproj -c Release
if errorlevel 1 (
    echo Build failed.
    exit /b 1
)
copy /y "Babel\bin\Release\Babel.dll" "Babel.dll" >nul
copy /y "Babel\bin\Release\Babel.json" "Babel.json" >nul
copy /y "Babel\bin\Release\Babel.deps.json" "Babel.deps.json" >nul
echo.
echo Build succeeded! Output is in:
echo   %~dp0Babel.dll
echo.
echo To load in FFXIV: Dalamud Settings ^> Experimental ^> Dev Plugin Locations ^> add %~dp0Babel.dll
endlocal
