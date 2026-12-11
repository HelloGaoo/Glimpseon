@echo off
setlocal
chcp 65001 >nul
cd /d "%~dp0"

echo ============================================
echo   Glimpseon build
echo ============================================
echo.

echo [1/4] Stopping running instances...
taskkill /F /IM GlimpseonMain.exe >nul 2>&1
taskkill /F /IM Glimpseon.exe >nul 2>&1
ping -n 2 127.0.0.1 >nul

echo [2/4] Building app + plugins (extra args: %*)...
echo.
dotnet build Glimpseon.slnx -v q --nologo --no-incremental %*
if errorlevel 1 (
    echo.
    echo ##########  BUILD FAILED  ##########
    echo Check the errors above. If it says MSB3021/MSB3027 "file is locked",
    echo the app is still running - close it and run build.bat again.
    echo.
    pause
    exit /b 1
)

echo [3/4] Checking plugin output...
if not exist "data\plugins\com.hellogaaoo.earthquake\EarthquakeWarning.dll" (
    echo ##########  PLUGIN MISSING  ##########
    echo Plugin project did not deploy to data\plugins\com.hellogaaoo.earthquake.
    echo.
    pause
    exit /b 1
)
echo     data\plugins\com.hellogaaoo.earthquake\EarthquakeWarning.dll    OK

echo.
echo [4/4] Artifacts:
for %%F in ("Glimpseon.exe" "app-1.0.0\GlimpseonMain.exe" "app-1.0.0\GlimpseonMain.dll" "data\plugins\com.hellogaaoo.earthquake\EarthquakeWarning.dll") do (
    if exist "%%~F" for %%T in ("%%~F") do echo     %%~F    %%~tT
)

echo.
echo ##########  BUILD OK  ##########
echo   launcher : dotnet\Glimpseon.exe
echo   app      : dotnet\app-1.0.0\GlimpseonMain.exe
echo   plugin   : dotnet\data\plugins\com.hellogaaoo.earthquake\EarthquakeWarning.dll
echo.
pause
