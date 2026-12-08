@echo off
setlocal EnableExtensions EnableDelayedExpansion
title=Patch DSH app.asar (same-size, HMR fix)
set "LOG=%~dp0patch-dsh.log"
echo ============================================================ >> "%LOG%"
echo   [%date% %time%] PATCH start >> "%LOG%"
echo ============================================================ >> "%LOG%"

echo.
echo [start] Патч DSH (same-size in-place). Лог: %LOG%

REM --- 1. Ожидание закрытия DSH (до 90 сек) ---
echo [step] ожидание закрытия DSH... >> "%LOG%"
set "waited=0"
:wait_loop
tasklist /FI "IMAGENAME eq DeepSeek Harness.exe" 2>nul | find /I "DeepSeek Harness.exe" >nul
if errorlevel 1 goto dsh_closed
set /a waited+=3
if !waited! geq 90 goto dsh_still_running
timeout /t 3 /nobreak >nul
goto wait_loop

:dsh_closed
echo [ok] DSH закрыт (ждал !waited! сек) >> "%LOG%"
echo [OK] DSH закрыт.

:find_node
set "NODE=C:\Users\About\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\node\bin\node.exe"
if not exist "%NODE%" (
    where node >nul 2>nul && set "NODE=node"
)
if not defined NODE (
    echo [err] node не найден >> "%LOG%"
    echo [ОШИБКА] node не найден. См. лог: %LOG%
    pause
    exit /b 2
)
echo [ok] node: %NODE% >> "%LOG%"
echo [OK] node: %NODE%

REM --- 2. Патч ---
echo [step] запуск patch_dsh.mjs... >> "%LOG%"
cd /d "%~dp0"
"%NODE%" "%~dp0patch_dsh.mjs" >> "%LOG%" 2>&1
set "RC=%ERRORLEVEL%"
echo [rc] patch_dsh.mjs = %RC% >> "%LOG%"

echo.
if "%RC%"=="0" (
    echo ============================================================
    echo   ГОТОВО: патч применён и проверен официальной библиотекой.
    echo   Можно открывать DeepSeek Harness.
    echo   Лог: %LOG%
    echo   Откат: restore-dsh.bat
    echo ============================================================
) else (
    echo ============================================================
    echo   ПАТЧ НЕ ПРИМЕНЁН (код %RC%). DSH не тронут.
    echo   Лог: %LOG% - отправь его @DO
    echo ============================================================
)
echo.
pause
exit /b %RC%

:dsh_still_running
echo [err] DSH не закрылся за 90 сек >> "%LOG%"
echo [ОШИБКА] DSH не закрылся за 90 секунд. Закрой вручную (и в трее) и запусти bat снова.
pause
exit /b 1