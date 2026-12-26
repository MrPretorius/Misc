ANALOGUE CLAUDE USAGE GAUGES (Windows 11)

SESSION (your current 5-hour window) and WEEKLY (all models)
on analogue dials. Each shows the percentage used and when that limit resets.

SETUP
1. Install Claude Code, if you do not have it. In PowerShell:
       irm https://claude.ai/install.ps1 | iex
   Then run "claude" once and sign in with your Claude plan (not an API key).
   To check, type /usage there: you should see your session and weekly bars.
2. Extract this folder from the zip, then double-click install.cmd.
   It builds AnalogUsage.exe with the compiler that ships with Windows and
   starts it. No administrator rights are needed.
   If Windows warns about a downloaded file: right-click the zip,
   Properties, Unblock, then extract it again.

USE
To resize, point at the gauge and drag the round grip that appears on its
lower-right rim, or hold Ctrl and turn the mouse wheel.
Drag to move. Right-click for refresh, style, size, keep above other windows,
start with Windows, and exit. Readings refresh every 5 minutes.
To see the dials move without Claude Code, exit the widget and run:
    "%LOCALAPPDATA%\AnalogUsage\AnalogUsage.exe" --demo 37 82

STYLES (right-click, Style)
Ivory instrument:  ivory dial, nickel rim, red zone from 80%.
White two-in-one:  one white classic-car gauge. The big dial and odometer show
                   the session, the small dial shows the week.
The next six show the session and the week on a gauge each, with the range from
80% in red:
Steampunk:         riveted brass and enamel, with cogs that turn with the needle.
Dieselpunk:        black cockpit dial on a bolted gunmetal plate.
Industrial:        yellow factory gauge with coloured zones and a digital display.
Modern:            flat white, with one coloured band and a large number.
Funky:             a flower with a face. Its eyes follow the needle.
Futuristic:        dark glass with light segments and a cursor.

HOW IT READS YOUR USAGE
It runs   claude -p "/usage" --output-format stream-json --verbose
and reads the "usage_report" in the answer. No model is called, and the
widget never handles your password or token. Anthropic marks this report
as experimental, so a future Claude Code update could change it.

IF THE NEEDLES REST BELOW ZERO
A plate under the dials says why. If Claude Code is in an unusual place, exit
the widget and set its full path on the "claude=" line of
%LOCALAPPDATA%\AnalogUsage\settings.ini (created when you first exit).

If Smart App Control is on, Windows may block a program you built yourself.

SOURCES
Usage report format: https://code.claude.com/docs/en/agent-sdk/typescript
/usage command:      https://code.claude.com/docs/en/costs
Claude Code setup:   https://code.claude.com/docs/en/setup

REMOVE
Run uninstall.cmd.
