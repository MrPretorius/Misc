@echo off
rem Removes the characters, their packs, the settings, the saved AI keys and the start-up entry.
taskkill /im DesktopShimeji.exe /f >nul 2>&1
timeout /t 1 /nobreak >nul
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v DesktopShimeji /f >nul 2>&1
for %%p in (claude openai gemini) do cmdkey /delete:DesktopShimeji/%%p >nul 2>&1
if exist "%LOCALAPPDATA%\DesktopShimeji" rmdir /s /q "%LOCALAPPDATA%\DesktopShimeji"
echo The characters have been removed.
pause
