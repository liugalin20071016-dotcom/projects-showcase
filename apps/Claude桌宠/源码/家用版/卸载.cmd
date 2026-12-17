@echo off
chcp 65001 >nul
echo.
echo 这会：关掉桌宠、取消开机自动打开、删掉它的设置。
echo 做完以后，把这整个文件夹删掉就卸载干净了。
echo.
pause
taskkill /IM ClaudePet.exe /F >nul 2>&1
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v ClaudePet /f >nul 2>&1
rmdir /s /q "%APPDATA%\ClaudePet" >nul 2>&1
rmdir /s /q "%LOCALAPPDATA%\ClaudePet" >nul 2>&1
echo.
echo 已经清理好了，现在可以删掉这个文件夹。
echo.
pause
