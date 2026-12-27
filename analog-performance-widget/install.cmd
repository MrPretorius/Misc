@echo off
rem Builds AnalogPerformance.exe from AnalogPerformance.cs with the compiler that ships with Windows, then starts it.
setlocal
set "FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319"
set "DEST=%LOCALAPPDATA%\AnalogPerformance"

if not exist "%FW%\csc.exe" (
  echo The .NET Framework 4 compiler was not found at "%FW%".
  goto fail
)

taskkill /im AnalogPerformance.exe /f >nul 2>&1
if not exist "%DEST%" mkdir "%DEST%"

echo Building the gauges...
"%FW%\csc.exe" /nologo /target:winexe /optimize+ /out:"%DEST%\AnalogPerformance.exe" ^
  /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\PresentationFramework.dll" ^
  /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\System.Xaml.dll" ^
  "%~dp0AnalogPerformance.cs"
if errorlevel 1 goto fail

rem The source is kept beside the program, so that the widget manager can tell which version it is.
copy /y "%~dp0AnalogPerformance.cs" "%DEST%\" >nul

start "" "%DEST%\AnalogPerformance.exe"
echo Done. The gauges are at the right of your desktop. Right-click them for options.
pause
exit /b 0

:fail
echo.
echo The widget was not installed. The lines above say why.
pause
exit /b 1
