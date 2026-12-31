@echo off
:: Disables Windows 11 Multi-Plane Overlay (MPO) via AMD's official DWM OverlayTestMode=5 registry key
:: Fixes 1-frame fast flashes/flickering on AMD Radeon + 4K 240Hz DSC + FreeSync VRR + HDR10
net session >nul 2>&1
if %errorLevel% neq 0 (
    powershell.exe -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)
reg add "HKLM\SOFTWARE\Microsoft\Windows\Dwm" /v OverlayTestMode /t REG_DWORD /d 5 /f
echo.
echo Windows Multi-Plane Overlay (MPO) disabled (OverlayTestMode = 5).
echo Takes full effect after your next Windows restart (or restart DWM/sign out).
timeout /t 5
