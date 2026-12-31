@echo off
title Fix LGTV Companion Network Discovery & Find 48-in LG OLED TV
net session >nul 2>&1
if %errorLevel% neq 0 (
    powershell.exe -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Fix-LGTV-Discovery.ps1"
echo.
pause
