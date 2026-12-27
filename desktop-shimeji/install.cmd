@echo off
rem Builds DesktopShimeji.exe from DesktopShimeji.cs with the compiler that ships with Windows, then starts it.
setlocal
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "DEST=%LOCALAPPDATA%\DesktopShimeji"

if not exist "%FW%\csc.exe" (
  echo The .NET Framework 4 compiler was not found at "%FW%".
  goto fail
)

taskkill /im DesktopShimeji.exe /f >nul 2>&1
if not exist "%DEST%" mkdir "%DEST%"

echo Building the characters...
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /out:"%DEST%\DesktopShimeji.exe" ^
  /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\PresentationFramework.dll" ^
  /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\System.Xaml.dll" ^
  /r:"%FW%\System.Web.Extensions.dll" "%~dp0DesktopShimeji.cs"
if errorlevel 1 goto fail

rem The source is kept beside the program, so that the widget manager can tell which version it is.
copy /y "%~dp0DesktopShimeji.cs" "%DEST%\" >nul

start "" "%DEST%\DesktopShimeji.exe" --characters
echo Done. Tick is on your desktop. Click it to talk, drag it around, or right-click it for options.
pause
exit /b 0

:fail
echo.
echo The widget was not installed. The lines above say why.
pause
exit /b 1
