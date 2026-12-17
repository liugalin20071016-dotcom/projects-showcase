@echo off
title 一键优化
echo 正在启动「一键优化」，老电脑可能要等十几秒，请稍候……
echo 如果 360 或其它安全软件弹窗询问，请选「允许」。
echo.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dpn0.ps1" %*
