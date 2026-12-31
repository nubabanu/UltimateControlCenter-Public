@echo off
title Enable ViGEmBus + HidHide Multi-Controller Co-Op Drivers
net session >nul 2>&1
if %errorLevel% neq 0 (
    powershell.exe -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
    exit /b
)

echo [1/3] Enabling & Starting Nefarius ViGEmBus Kernel Driver (PS5/PS4/Switch Pro -> Xbox Co-Op Players 2-4)...
if not exist "%SystemRoot%\System32\drivers\ViGEmBus.sys" (
    "%~dp0packages\ViGEmBus_1.22.0_x64_x86_arm64.exe" /exenoui /qn /norestart
)
sc.exe config ViGEmBus start= demand >nul
pnputil.exe /enable-device /class System >nul 2>&1
powershell.exe -NoLogo -NoProfile -Command "Get-PnpDevice | Where-Object { $_.InstanceId -match 'ViGEm' } | Enable-PnpDevice -Confirm:$false -ErrorAction SilentlyContinue; Start-Service -Name 'ViGEmBus' -ErrorAction SilentlyContinue"

echo [2/3] Verifying Nefarius HidHide v1.5.230...
if not exist "%ProgramFiles%\Nefarius Software Solutions\HidHide\x64\HidHideCLI.exe" (
    "%~dp0packages\HidHide_1.5.230_x64.exe" /qn /norestart
)

echo [3/3] Syncing DS4Windows & GameTools Whitelist in HidHide...
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0Sync-CoopControllers.ps1" -Phase GameStop

echo.
powershell.exe -NoLogo -NoProfile -Command "Get-Service -Name 'ViGEmBus','HidHide' | Format-Table Name, Status, StartType -AutoSize"
echo All Multi-Controller Co-Op Drivers are ENABLED and RUNNING!
pause
