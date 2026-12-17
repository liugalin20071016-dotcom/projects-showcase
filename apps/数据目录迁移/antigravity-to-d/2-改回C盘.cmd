@echo off
net session >nul 2>&1
if not errorlevel 1 goto go
powershell -NoProfile -Command "Start-Process powershell -Verb RunAs -ArgumentList '-NoProfile -ExecutionPolicy Bypass -NoExit -File \"%~dp0switch.ps1\" -Rollback'"
exit /b
:go
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0switch.ps1" -Rollback
pause
