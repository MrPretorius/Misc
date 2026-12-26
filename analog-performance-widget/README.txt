PC PERFORMANCE GAUGES (Windows 11)

Three desktop gauges in the spirit of the Windows 7 CPU Meter gadget:
PROCESSOR, MEMORY and NETWORK. Each is a widget of its own, with its own place,
size and style. They match the Claude usage gauges and can run beside them.

SETUP
Extract this folder from the zip, then double-click install.cmd.
It builds AnalogPerformance.exe with the compiler that ships with Windows and
starts it. No administrator rights are needed.
If Windows warns about a downloaded file: right-click the zip,
Properties, Unblock, then extract it again.
If Smart App Control is on, Windows may block a program you built yourself.

USE
Drag a gauge to move it.
To resize it, point at it and drag the round grip that appears on its
lower-right rim, or hold Ctrl and turn the mouse wheel.
Right-click a gauge for its style, size, keep above other windows, and close.
The same menu has, for all of them: Gauges (tick the ones you want to see),
Task Manager, start with Windows, and exit. Readings refresh every second.
If you close all three, start the program again to bring them back.
It is one program, so Task Manager lists AnalogPerformance once.
To see the dials with fixed readings, exit the widget and run:
    "%LOCALAPPDATA%\AnalogPerformance\AnalogPerformance.exe" --demo 37 62 48 3.5
(processor %, memory %, download and upload in Mbit/s)

STYLES (right-click, Style)
White classic:     white classic-car gauge with an odometer.
Ivory instrument:  ivory dial with a nickel rim. Processor and memory have a
                   red zone from 80%.
Steampunk:         riveted brass and enamel, with cogs that turn with the needle.
Dieselpunk:        black cockpit dial on a bolted gunmetal plate.
Industrial:        yellow factory gauge with coloured zones and a digital display.
Modern:            flat white, with one coloured band and a large number.
Funky:             a flower with a face. Its eyes follow the needle.
Futuristic:        dark glass with light segments and a cursor.
For processor and memory, all six of these mark the range from 80% in red.

WHAT THE NUMBERS MEAN
Processor:  the share of the last second in which the processor was not idle,
            over all cores. "1 MIN AVG" is the average of the last minute.
Memory:     physical memory in use, as a percentage and in GB.
Network:    download plus upload, in megabits a second, with each one written
            below. Each tenfold step (1, 10, 100, 1000) gets the same room on
            the dial, so light and heavy traffic both move the needle. "1K" is
            1000. Above that the needle stays at the end; the counter goes on.
            It reads one network interface, local traffic included. Automatic
            follows the one Windows uses to reach the internet (cable, Wi-Fi
            or a VPN). To pick another: right-click the gauge, Interface.
            The widget sends nothing itself.
Expect small differences from Task Manager, which samples at other moments.
Tools that count turbo speed ("% Processor Utility") show a higher processor
figure; this gauge matches Windows' "% Processor Time".
On a PC with more than 64 logical processors, only one group of them is read.

SOURCES
Processor: https://learn.microsoft.com/windows/win32/api/processthreadsapi/nf-processthreadsapi-getsystemtimes
Memory:    https://learn.microsoft.com/windows/win32/api/sysinfoapi/ns-sysinfoapi-memorystatusex
Network:   https://learn.microsoft.com/windows/win32/api/netioapi/nf-netioapi-getifentry2
           https://learn.microsoft.com/windows/win32/api/iphlpapi/nf-iphlpapi-getbestinterface

REMOVE
Run uninstall.cmd.
