REM НЕ ПРИМЕНЯТЬ: локальные правки платформы DSH запрещены (решение владельца 08.12.2026, AGENTS.md).
REM Файл сохранён как документация подхода. См. README.md.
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
echo [start] Р’РѕСЃСЃС‚Р°РЅРѕРІР»РµРЅРёРµ РѕСЂРёРіРёРЅР°Р»СЊРЅРѕРіРѕ app.asar РёР· Р±СЌРєР°РїР°. Р›РѕРі: %LOG%

if not exist "%BAK%" (
    echo [err] Р±СЌРєР°Рї РЅРµ РЅР°Р№РґРµРЅ: %BAK% >> "%LOG%"
    echo [РћРЁРР‘РљРђ] Р±СЌРєР°Рї РЅРµ РЅР°Р№РґРµРЅ:
    echo   %BAK%
    echo РќРµС‚ Р±СЌРєР°РїР° - РІРѕСЃСЃС‚Р°РЅРѕРІР»РµРЅРёРµ РЅРµРІРѕР·РјРѕР¶РЅРѕ.
    pause
    exit /b 3
)
echo [ok] Р±СЌРєР°Рї РЅР°Р№РґРµРЅ: %BAK% >> "%LOG%"
echo [OK] Р±СЌРєР°Рї РЅР°Р№РґРµРЅ.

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

REM --- 2. Р’РѕСЃСЃС‚Р°РЅРѕРІР»РµРЅРёРµ ---
echo [step] РєРѕРїРёСЂРѕРІР°РЅРёРµ Р±СЌРєР°РїР° РїРѕРІРµСЂС… app.asar... >> "%LOG%"
copy /Y "%BAK%" "%ASAR%" >> "%LOG%" 2>&1
if errorlevel 1 (
    echo [err] РєРѕРїРёСЂРѕРІР°РЅРёРµ РЅРµ СѓРґР°Р»РѕСЃСЊ >> "%LOG%"
    echo [РћРЁРР‘РљРђ] РќРµ СѓРґР°Р»РѕСЃСЊ РІРѕСЃСЃС‚Р°РЅРѕРІРёС‚СЊ С„Р°Р№Р». РЎРј. Р»РѕРі: %LOG%
    pause
    exit /b 4
)
echo [ok] РІРѕСЃСЃС‚Р°РЅРѕРІР»РµРЅРёРµ РІС‹РїРѕР»РЅРµРЅРѕ >> "%LOG%"

REM --- 3. Р’РµСЂРёС„РёРєР°С†РёСЏ: СЂР°Р·РјРµСЂ СЃРѕРІРїР°РґР°РµС‚ СЃ Р±СЌРєР°РїРѕРј ---
for %%A in ("%BAK%") do set "BAKSIZE=%%~zA"
for %%A in ("%ASAR%") do set "CURSIZE=%%~zA"
echo [verify] Р±СЌРєР°Рї=%BAKSIZE% С‚РµРєСѓС‰РёР№=%CURSIZE% >> "%LOG%"
if not "%BAKSIZE%"=="%CURSIZE%" (
    echo [err] СЂР°Р·РјРµСЂС‹ РЅРµ СЃРѕРІРїР°РґР°СЋС‚ >> "%LOG%"
    echo [РћРЁРР‘РљРђ] Р Р°Р·РјРµСЂ РЅРµ СЃРѕРІРїР°Р». РЎРј. Р»РѕРі: %LOG%
    pause
    exit /b 5
)
echo [ok] СЂР°Р·РјРµСЂС‹ СЃРѕРІРїР°РґР°СЋС‚ (%CURSIZE% Р±Р°Р№С‚) >> "%LOG%"

echo.
echo ============================================================
echo   Р“РћРўРћР’Рћ: РѕСЂРёРіРёРЅР°Р»СЊРЅС‹Р№ app.asar РІРѕСЃСЃС‚Р°РЅРѕРІР»РµРЅ.
echo   РњРѕР¶РЅРѕ РѕС‚РєСЂС‹РІР°С‚СЊ DeepSeek Harness.
echo ============================================================
echo.
pause
exit /b 0

:dsh_still_running
echo [err] DSH РЅРµ Р·Р°РєСЂС‹Р»СЃСЏ Р·Р° 90 СЃРµРє >> "%LOG%"
echo [РћРЁРР‘РљРђ] DSH РЅРµ Р·Р°РєСЂС‹Р»СЃСЏ Р·Р° 90 СЃРµРєСѓРЅРґ. Р—Р°РєСЂРѕР№ РІСЂСѓС‡РЅСѓСЋ (Рё РІ С‚СЂРµРµ) Рё Р·Р°РїСѓСЃС‚Рё bat СЃРЅРѕРІР°.
pause
exit /b 1