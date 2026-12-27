@echo off
rem Removes the widget manager, its settings, its start-up entry and its icons. The widgets stay.
taskkill /im WidgetManager.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v WidgetManager /f >nul 2>&1
powershell -NoProfile -Command "foreach ($p in 'Desktop', 'Programs') { Remove-Item -ErrorAction SilentlyContinue ([Environment]::GetFolderPath($p) + '\Widget Manager.lnk') }"
if exist "%LOCALAPPDATA%\WidgetManager" rmdir /s /q "%LOCALAPPDATA%\WidgetManager"
echo The widget manager has been removed. The widgets themselves are still there.
pause
