@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0Scenes.ps1" -Action Status
pause
