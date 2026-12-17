@echo off
chcp 65001 >nul
echo.
echo 这会：退出桌宠、关掉开机自启、删掉开始菜单快捷方式、删掉它的设置和缓存。
echo 程序文件夹本身（包括源码）不会删，确认不要了再自己删。
echo.
pause
taskkill /IM ClaudePet.exe /F >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v ClaudePet /f >nul 2>&1
del "%APPDATA%\Microsoft\Windows\Start Menu\Programs\Claude桌宠.lnk" >nul 2>&1
rmdir /s /q "%APPDATA%\ClaudePet" >nul 2>&1
rmdir /s /q "%LOCALAPPDATA%\ClaudePet" >nul 2>&1
echo.
echo 已清理。
echo Claude Code 的联动配置在 %USERPROFILE%\.claude\settings.json 的 "hooks" 那一段：
echo 桌宠没开时这些命令会静默失败，不删也没影响；要彻底停用就把那一段删掉。
echo.
pause
