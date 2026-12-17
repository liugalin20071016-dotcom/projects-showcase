@echo off
rem stdio MCP gateway launcher for external clients (e.g. ZCode).
rem Resolves a Python 3.12+ the same way as scripts/Common.ps1 Find-HubPython:
rem HUB_PYTHON, then .venv, then PATH, then the Codex bundled runtime.
rem Stdio is passed through untouched; all arguments are forwarded, e.g. --agent zcode.
setlocal
set "HUBROOT=%~dp0"
set "PY="
if defined HUB_PYTHON set "PY=%HUB_PYTHON%"
if not defined PY if exist "%HUBROOT%.venv\Scripts\python.exe" set "PY=%HUBROOT%.venv\Scripts\python.exe"
if not defined PY (
    python -c "import sys; assert sys.version_info >= (3, 12)" >nul 2>nul
    if not errorlevel 1 set "PY=python"
)
if not defined PY set "PY=%USERPROFILE%\.cache\codex-runtimes\codex-primary-runtime\dependencies\python\python.exe"
"%PY%" "%HUBROOT%hub\mcp_server.py" %*
endlocal & exit /b %ERRORLEVEL%
