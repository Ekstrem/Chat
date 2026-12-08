@echo off
setlocal EnableExtensions EnableDelayedExpansion
title=Restore DSH app.asar from backup
set "LOG=%~dp0restore-dsh.log"
set "ASAR=C:\Users\About\AppData\Local\Programs\DeepSeek Harness\resources\app.asar"
set "BAK=%ASAR%.bak-20261208"

echo ============================================================ >> "%LOG%"
echo   [%date% %time%] RESTORE start >> "%LOG%"
echo ============================================================ >> "%LOG%"

echo.
echo [start] Восстановление оригинального app.asar из бэкапа. Лог: %LOG%

if not exist "%BAK%" (
    echo [err] бэкап не найден: %BAK% >> "%LOG%"
    echo [ОШИБКА] бэкап не найден:
    echo   %BAK%
    echo Нет бэкапа - восстановление невозможно.
    pause
    exit /b 3
)
echo [ok] бэкап найден: %BAK% >> "%LOG%"
echo [OK] бэкап найден.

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

REM --- 2. Восстановление ---
echo [step] копирование бэкапа поверх app.asar... >> "%LOG%"
copy /Y "%BAK%" "%ASAR%" >> "%LOG%" 2>&1
if errorlevel 1 (
    echo [err] копирование не удалось >> "%LOG%"
    echo [ОШИБКА] Не удалось восстановить файл. См. лог: %LOG%
    pause
    exit /b 4
)
echo [ok] восстановление выполнено >> "%LOG%"

REM --- 3. Верификация: размер совпадает с бэкапом ---
for %%A in ("%BAK%") do set "BAKSIZE=%%~zA"
for %%A in ("%ASAR%") do set "CURSIZE=%%~zA"
echo [verify] бэкап=%BAKSIZE% текущий=%CURSIZE% >> "%LOG%"
if not "%BAKSIZE%"=="%CURSIZE%" (
    echo [err] размеры не совпадают >> "%LOG%"
    echo [ОШИБКА] Размер не совпал. См. лог: %LOG%
    pause
    exit /b 5
)
echo [ok] размеры совпадают (%CURSIZE% байт) >> "%LOG%"

echo.
echo ============================================================
echo   ГОТОВО: оригинальный app.asar восстановлен.
echo   Можно открывать DeepSeek Harness.
echo ============================================================
echo.
pause
exit /b 0

:dsh_still_running
echo [err] DSH не закрылся за 90 сек >> "%LOG%"
echo [ОШИБКА] DSH не закрылся за 90 секунд. Закрой вручную (и в трее) и запусти bat снова.
pause
exit /b 1