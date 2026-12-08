REM НЕ ПРИМЕНЯТЬ: локальные правки платформы DSH запрещены (решение владельца 08.12.2026, AGENTS.md).
REM Файл сохранён как документация подхода. См. README.md.
@echo off
setlocal EnableExtensions EnableDelayedExpansion
title=Patch DSH app.asar (same-size, HMR fix)
set "LOG=%~dp0patch-dsh.log"
echo ============================================================ >> "%LOG%"
echo   [%date% %time%] PATCH start >> "%LOG%"
echo ============================================================ >> "%LOG%"

echo.
echo [start] РџР°С‚С‡ DSH (same-size in-place). Р›РѕРі: %LOG%

REM --- 1. РћР¶РёРґР°РЅРёРµ Р·Р°РєСЂС‹С‚РёСЏ DSH (РґРѕ 90 СЃРµРє) ---
echo [step] РѕР¶РёРґР°РЅРёРµ Р·Р°РєСЂС‹С‚РёСЏ DSH... >> "%LOG%"
set "waited=0"
:wait_loop
tasklist /FI "IMAGENAME eq DeepSeek Harness.exe" 2>nul | find /I "DeepSeek Harness.exe" >nul
if errorlevel 1 goto dsh_closed
set /a waited+=3
if !waited! geq 90 goto dsh_still_running
timeout /t 3 /nobreak >nul
goto wait_loop

:dsh_closed
echo [ok] DSH Р·Р°РєСЂС‹С‚ (Р¶РґР°Р» !waited! СЃРµРє) >> "%LOG%"
echo [OK] DSH Р·Р°РєСЂС‹С‚.

:find_node
set "NODE=C:\Users\About\.dsh\dsh-runtimes\dsh-primary-runtime\dependencies\node\bin\node.exe"
if not exist "%NODE%" (
    where node >nul 2>nul && set "NODE=node"
)
if not defined NODE (
    echo [err] node РЅРµ РЅР°Р№РґРµРЅ >> "%LOG%"
    echo [РћРЁРР‘РљРђ] node РЅРµ РЅР°Р№РґРµРЅ. РЎРј. Р»РѕРі: %LOG%
    pause
    exit /b 2
)
echo [ok] node: %NODE% >> "%LOG%"
echo [OK] node: %NODE%

REM --- 2. РџР°С‚С‡ ---
echo [step] Р·Р°РїСѓСЃРє patch_dsh.mjs... >> "%LOG%"
cd /d "%~dp0"
"%NODE%" "%~dp0patch_dsh.mjs" >> "%LOG%" 2>&1
set "RC=%ERRORLEVEL%"
echo [rc] patch_dsh.mjs = %RC% >> "%LOG%"

echo.
if "%RC%"=="0" (
    echo ============================================================
    echo   Р“РћРўРћР’Рћ: РїР°С‚С‡ РїСЂРёРјРµРЅС‘РЅ Рё РїСЂРѕРІРµСЂРµРЅ РѕС„РёС†РёР°Р»СЊРЅРѕР№ Р±РёР±Р»РёРѕС‚РµРєРѕР№.
    echo   РњРѕР¶РЅРѕ РѕС‚РєСЂС‹РІР°С‚СЊ DeepSeek Harness.
    echo   Р›РѕРі: %LOG%
    echo   РћС‚РєР°С‚: restore-dsh.bat
    echo ============================================================
) else (
    echo ============================================================
    echo   РџРђРўР§ РќР• РџР РРњР•РќРЃРќ (РєРѕРґ %RC%). DSH РЅРµ С‚СЂРѕРЅСѓС‚.
    echo   Р›РѕРі: %LOG% - РѕС‚РїСЂР°РІСЊ РµРіРѕ @DO
    echo ============================================================
)
echo.
pause
exit /b %RC%

:dsh_still_running
echo [err] DSH РЅРµ Р·Р°РєСЂС‹Р»СЃСЏ Р·Р° 90 СЃРµРє >> "%LOG%"
echo [РћРЁРР‘РљРђ] DSH РЅРµ Р·Р°РєСЂС‹Р»СЃСЏ Р·Р° 90 СЃРµРєСѓРЅРґ. Р—Р°РєСЂРѕР№ РІСЂСѓС‡РЅСѓСЋ (Рё РІ С‚СЂРµРµ) Рё Р·Р°РїСѓСЃС‚Рё bat СЃРЅРѕРІР°.
pause
exit /b 1