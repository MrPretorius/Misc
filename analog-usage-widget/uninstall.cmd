@echo off
rem Removes the widget, its settings and its start-up entry. Claude Code is left alone.
taskkill /im AnalogUsage.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v AnalogUsage /f >nul 2>&1
if exist "%LOCALAPPDATA%\AnalogUsage" rmdir /s /q "%LOCALAPPDATA%\AnalogUsage"
echo The gauges have been removed.
pause
