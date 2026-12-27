@echo off
rem Builds WidgetManager.exe from WidgetManager.cs with the compiler that ships with Windows, then starts it.
setlocal
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "DEST=%LOCALAPPDATA%\WidgetManager"

if not exist "%FW%\csc.exe" (
  echo The .NET Framework 4 compiler was not found at "%FW%".
  goto fail
)

taskkill /im WidgetManager.exe /f >nul 2>&1
if not exist "%DEST%" mkdir "%DEST%"

echo Building the widget manager...
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /out:"%DEST%\WidgetManager.exe" ^
  /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\PresentationFramework.dll" ^
  /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\System.Xaml.dll" ^
  /r:"%FW%\System.Web.Extensions.dll" "%~dp0WidgetManager.cs"
if errorlevel 1 goto fail

rem The source is kept beside the program, so that the manager can tell which version it is.
copy /y "%~dp0WidgetManager.cs" "%DEST%\" >nul
copy /y "%~dp0widgets.json" "%DEST%\" >nul
copy /y "%~dp0WidgetManager.ico" "%DEST%\" >nul

rem An icon on the desktop and in the Start menu, to open the panel or bring it to the front.
powershell -NoProfile -Command "$d = $env:LOCALAPPDATA + '\WidgetManager\'; foreach ($p in 'Desktop', 'Programs') { $s = (New-Object -ComObject WScript.Shell).CreateShortcut([Environment]::GetFolderPath($p) + '\Widget Manager.lnk'); $s.TargetPath = $d + 'WidgetManager.exe'; $s.WorkingDirectory = $d; $s.IconLocation = $d + 'WidgetManager.ico'; $s.Save() }"

start "" "%DEST%\WidgetManager.exe"
echo Done. The widget manager is on your desktop. Its icon, Widget Manager, is there and in the Start menu.
pause
exit /b 0

:fail
echo.
echo The widget manager was not installed. The lines above say why.
pause
exit /b 1
