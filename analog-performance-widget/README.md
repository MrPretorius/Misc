# Analogue PC performance gauges

Three Windows 11 desktop widgets that show processor, memory and network use on old-style analogue dials. Each has its own place, size and style. They match the [Claude usage gauges](../analog-usage-widget) and can run beside them.

White classic:

![White processor, memory and network gauges](docs/preview-classic.png)

Ivory instrument:

![Ivory processor, memory and network gauges](docs/preview-ivory.png)

Steampunk, dieselpunk, industrial, modern, funky and futuristic. The steampunk cogs turn with the needle, and the funky face watches it:

![Processor, memory and network gauges in the six other styles](docs/preview-more-styles.png)

Right-click a gauge and choose Style to change it. The previews show sample readings.

## Install

Download this repository (Code, then Download ZIP), extract it and double-click `install.cmd` in this folder. It builds the app with the compiler that ships with Windows and starts it.

[README.txt](README.txt) covers daily use, what the numbers mean, and removal.

## How it works

One small program runs all three gauges. Once a second it asks Windows for:

- **Processor:** busy and idle time, from [`GetSystemTimes`](https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes).
- **Memory:** physical memory in use, from [`GlobalMemoryStatusEx`](https://learn.microsoft.com/windows/win32/api/sysinfoapi/nf-sysinfoapi-globalmemorystatusex).
- **Network:** bytes in and out on the interface that leads to the internet, or on one you pick from its right-click menu, from [`GetIfEntry2`](https://learn.microsoft.com/windows/win32/api/netioapi/nf-netioapi-getifentry2).

Everything is in `AnalogPerformance.cs` (C# 5, WPF). To try the look with fixed readings, run `AnalogPerformance.exe --demo 37 62 48 3.5`.

## Status

Runs on Windows 11 (25H2), where its readings averaged within 0.1 percentage points (processor, memory) and 2 Mbit/s (network) of Windows' own counters. It used about 0.5% of a quad-core laptop's processor.
