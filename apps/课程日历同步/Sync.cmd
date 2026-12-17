@echo off
setlocal
rem Usage: Sync.cmd setup ^| check ^| sync
chcp 65001 >nul
set "PY=%CALSYNC_PYTHON%"
if "%PY%"=="" set "PY=C:\Users\<user>\.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe"
if not exist "%PY%" (
  echo Python not found: %PY%
  echo Set CALSYNC_PYTHON to a Python 3.12+ python.exe
  exit /b 1
)
"%PY%" -I "%~dp0calsync.py" %*
