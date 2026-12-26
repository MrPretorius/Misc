# Analogue Claude usage gauges

A Windows 11 desktop widget that shows how much of your Claude session and weekly limits you have used, on old-style analogue dials. Right-click it to switch style, and drag the grip on its rim to resize it.

| Ivory instrument | White two-in-one |
| --- | --- |
| ![Two ivory gauges, session and weekly](docs/preview-ivory.png) | ![White gauge with a big session dial and a small weekly dial](docs/preview-classic.png) |

Six more styles show the session and the week on a gauge each: steampunk, dieselpunk, industrial, modern, funky and futuristic.

![Session and weekly gauges in the six other styles](docs/preview-more-styles.png)

## Install

1. Install [Claude Code](https://code.claude.com/docs/en/setup), run `claude` once and sign in with your Claude plan.
2. Download this repository (Code, then Download ZIP), extract it and double-click `install.cmd` in this folder. It builds the app with the compiler that ships with Windows and starts it.

[README.txt](README.txt) covers daily use, troubleshooting and removal.

## How it works

The widget runs `claude -p "/usage" --output-format stream-json --verbose` every 5 minutes and reads the [`usage_report`](https://code.claude.com/docs/en/agent-sdk/typescript) in the answer. It never handles your password or token. Anthropic marks the report as experimental, so its format may change.

Everything is in `AnalogUsage.cs` (C# 5, WPF). To try the look without Claude Code, run `AnalogUsage.exe --demo 37 82`.

## Status

Runs on Windows 11, where its readings matched `/usage` in Claude Code 2.1.358.
