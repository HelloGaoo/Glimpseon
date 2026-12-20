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

echo [2/4] Building app + tools (extra args: %*)...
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

echo.
echo [3/4] Artifacts:
for %%F in ("Glimpseon.exe" "app-1.0.0\GlimpseonMain.exe" "app-1.0.0\GlimpseonMain.dll" "app-1.0.0\Glimpseon.Sdk.dll") do (
    if exist "%%~F" for %%T in ("%%~F") do echo     %%~F    %%~tT
)

echo.
echo [4/4] Smoke regression...
if /i "%SKIP_SMOKE%"=="1" (
    echo     SKIP_SMOKE=1 skipped
) else (
    where python >nul 2>&1
    if errorlevel 1 (
        echo     [WARN] python not found  smoke skipped
    ) else (
        python "%~dp0tools\smoke-test.py" --exe "%~dp0app-1.0.0\GlimpseonMain.exe"
        if errorlevel 1 (
            echo.
            echo ##########  SMOKE FAILED  ##########
            echo Startup / widgets / jank / error log check failed - see output above.
            echo Set SKIP_SMOKE=1 to skip during local debugging.
            echo.
            pause
            exit /b 1
        )
    )
)

echo.
echo ##########  BUILD OK  ##########
echo   launcher : dotnet\Glimpseon.exe
echo   app      : dotnet\app-1.0.0\GlimpseonMain.exe
echo   tools    : tools\PluginPublisher.App\bin\Debug\net10.0-windows10.0.19041.0\PluginPublisher.exe
echo.
pause
