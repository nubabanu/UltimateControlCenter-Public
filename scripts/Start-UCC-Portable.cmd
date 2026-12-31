@echo off
setlocal
title Ultimate Control Center — Zero-Footprint Portable SSD/USB Mode
set "UCC_PORTABLE_USB=1"
set "HERE=%~dp0"
if exist "%HERE%UltimateControlCenter.exe" (
    set "UCC_GAMETOOLS_DIR=%HERE%"
    start "" "%HERE%UltimateControlCenter.exe"
    exit /b 0
)
if exist "%HERE%ControlCenter\app\UltimateControlCenter.exe" (
    set "UCC_GAMETOOLS_DIR=%HERE%"
    start "" "%HERE%ControlCenter\app\UltimateControlCenter.exe"
    exit /b 0
)
if exist "%HERE%..\app\UltimateControlCenter.exe" (
    start "" "%HERE%..\app\UltimateControlCenter.exe"
    exit /b 0
)
echo UltimateControlCenter.exe not found next to Start-UCC-Portable.cmd.
pause
