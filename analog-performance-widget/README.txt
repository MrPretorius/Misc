PC PERFORMANCE GAUGES (Windows 11)

PROCESSOR, MEMORY and NETWORK use on analogue dials, in the spirit of the
Windows 7 CPU Meter gadget. It matches the Claude usage gauges and can run beside them.

SETUP
Extract this folder from the zip, then double-click install.cmd.
It builds AnalogPerformance.exe with the compiler that ships with Windows and
starts it. No administrator rights are needed.
If Windows warns about a downloaded file: right-click the zip,
Properties, Unblock, then extract it again.
If Smart App Control is on, Windows may block a program you built yourself.

USE
To resize, point at the gauge and drag the round grip that appears on its
lower-right rim, or hold Ctrl and turn the mouse wheel.
Drag to move. Right-click for Task Manager, style, size, keep above other
windows, start with Windows, and exit. Readings refresh every second.
To see the dials with fixed readings, exit the widget and run:
    "%LOCALAPPDATA%\AnalogPerformance\AnalogPerformance.exe" --demo 37 62 48 3.5
(processor %, memory %, download and upload in Mbit/s)

STYLES (right-click, Style)
White classic:     two white classic-car gauges. The first shows the processor on
                   its big dial and memory on its small one. The second shows
                   the network.
Ivory instrument:  three ivory dials with nickel rims. Processor and memory have
                   a red zone from 80%.

WHAT THE NUMBERS MEAN
Processor:  the share of the last second in which the processor was not idle,
            over all cores. "1 MIN AVG" is the average of the last minute.
Memory:     physical memory in use, as a percentage and in GB.
Network:    download plus upload, in megabits a second, with each one written
            below. Each tenfold step (1, 10, 100, 1000) gets the same room on
            the dial, so light and heavy traffic both move the needle. "1K" is
            1000. Above that the needle stays at the end; the counter goes on.
            It follows the adapter Windows uses to reach the internet (cable,
            Wi-Fi or a VPN), and includes local traffic on that adapter. A
            second adapter is not counted. The widget sends nothing itself.
Expect small differences from Task Manager, which samples at other moments.
On a PC with more than 64 logical processors, only one group of them is read.

SOURCES
Processor: https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes
Memory:    https://learn.microsoft.com/windows/win32/api/sysinfoapi/ns-sysinfoapi-memorystatusex
Network:   https://learn.microsoft.com/windows/win32/api/netioapi/nf-netioapi-getifentry2
           https://learn.microsoft.com/windows/win32/api/iphlpapi/nf-iphlpapi-getbestinterface

REMOVE
Run uninstall.cmd.
