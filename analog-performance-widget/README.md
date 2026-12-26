# Analogue PC performance gauges

A Windows 11 desktop widget that shows processor, memory and network use on old-style analogue dials. It shares the look, resizing and right-click menu of the [Claude usage gauges](../analog-usage-widget) and can run beside them.

White classic:

![Two white gauges: processor with a small memory dial, and network](docs/preview-classic.png)

Ivory instrument:

![Three ivory gauges: processor, memory and network](docs/preview-ivory.png)

## Install

Download this repository (Code, then Download ZIP), extract it and double-click `install.cmd` in this folder. It builds the app with the compiler that ships with Windows and starts it.

[README.txt](README.txt) covers daily use, what the numbers mean, and removal.

## How it works

Once a second the widget asks Windows for:

- **Processor:** busy and idle time, from [`GetSystemTimes`](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes).
- **Memory:** physical memory in use, from [`GlobalMemoryStatusEx`](https://learn.microsoft.com/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex).
- **Network:** bytes in and out on the adapter that leads to the internet, from [`GetIfEntry2`](https://learn.microsoft.com/windows/win32/api/netioapi/nf-netioapi-getifentry2).

Everything is in `AnalogPerformance.cs` (C# 5, WPF). To try the look with fixed readings, run `AnalogPerformance.exe --demo 37 62 48 3.5`.

## Status

Tested under Wine only. Not yet checked on Windows 11.
