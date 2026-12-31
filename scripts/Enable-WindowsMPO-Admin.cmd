@echo off
:: Re-enables Windows 11 Multi-Plane Overlay (MPO) by removing OverlayTestMode
net session >nul 2>&1
if %errorLevel% neq 0 (
    powershell.exe -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
reg delete "HKLM\SOFTWARE\Microsoft\Windows\Dwm" /v OverlayTestMode /f
echo.
echo Windows Multi-Plane Overlay (MPO) restored to Windows default.
timeout /t 5
