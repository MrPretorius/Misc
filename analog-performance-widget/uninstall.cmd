@echo off
rem Removes the widget, its settings and its start-up entry.
taskkill /im AnalogPerformance.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v AnalogPerformance /f >nul 2>&1
if exist "%LOCALAPPDATA%\AnalogPerformance" rmdir /s /q "%LOCALAPPDATA%\AnalogPerformance"
echo The gauges have been removed.
pause
