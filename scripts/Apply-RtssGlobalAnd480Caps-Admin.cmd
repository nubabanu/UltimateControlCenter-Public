@echo off
powershell.exe -NoLogo -NoProfile -Command "Start-Process powershell.exe -Verb RunAs -ArgumentList '-NoLogo -NoProfile -ExecutionPolicy Bypass -File \"%~dp0Apply-RtssGlobalAnd480Caps-Admin.ps1\"'"
