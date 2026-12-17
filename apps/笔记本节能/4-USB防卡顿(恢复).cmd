@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0UsbNoSuspend.ps1" -Action Restore
