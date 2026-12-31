@echo off
title Install LGTV Companion + Sync RTSS Caps
net session >nul 2>&1
if %errorLevel% neq 0 (
    echo Requesting Administrator rights...
    powershell.exe -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

echo [1/3] Installing LGTV Companion Windows Service (Zero-Remote LG webOS OLED TV Control)...
if exist "%~dp0LGTVCompanion\LGTV.Companion.Setup.x64.msi" (
    msiexec.exe /i "%~dp0LGTVCompanion\LGTV.Companion.Setup.x64.msi" /qb
)

echo [2/3] Syncing RTSS VRR Cap Table...
if exist "%~dp0..\SystemState\rtss" (
    copy /Y "%~dp0rtss-caps.json" "%~dp0..\SystemState\rtss\rtss-caps.json" >nul 2>&1
)
if exist "%PUBLIC%\Documents\GameTools-System" (
    copy /Y "%~dp0rtss-caps.json" "%PUBLIC%\Documents\GameTools-System\rtss-caps.json" >nul 2>&1
)
schtasks /Run /TN "GameTools-RtssCaps" >nul 2>&1

echo [3/3] Opening LGTV Companion UI for one-time Wi-Fi/LAN pairing...
echo   1. Make sure your LG OLED TV is turned ON and connected to your home Wi-Fi/LAN.
echo   2. Click 'Configure' -> 'Scan' in LGTV Companion (keep 'Blank screen when idle' UNCHECKED so movies never blank!).
echo   3. Click 'Accept' on the popup on your LG TV screen.
if exist "%ProgramFiles%\LGTV Companion\LGTV Companion.exe" (
    start "" "%ProgramFiles%\LGTV Companion\LGTV Companion.exe"
)
echo.
echo All done! You can close this window.
pause
