@echo off
chcp 65001 >nul
title 手机声音 → 电脑（关掉这个窗口就停止）
cd /d "%~dp0scrcpy"

:start
echo.
echo 等待手机连接……（C 线插好；手机已开 USB 调试，第一次要在手机上点「允许」）
.\adb.exe wait-for-device
echo 已连接，开始传声音：手机会静音，声音从电脑耳机出来，和游戏混在一起。
echo 关掉这个窗口就停止。
echo.
.\scrcpy.exe --no-video --no-window --no-control --require-audio --audio-buffer=50
echo.
echo scrcpy 已停止（线被拔掉或出错，原因看上面）。
echo 按任意键重新连接；不用了就直接关掉窗口。
pause >nul
goto start
