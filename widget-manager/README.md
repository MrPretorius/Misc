# Widget manager

A Windows 11 app that starts, stops, installs, updates and removes the widgets in this repository, itself included.

![The window, with an example of an update waiting](docs/preview.png)

## Install

The easiest way is the [installer](../widget-installer), which brings the manager and the widgets you choose.

To build it yourself instead, download this repository (Code, then Download ZIP), extract it and double-click `install.cmd` in this folder. It builds the program with the compiler that ships with Windows and starts it. The other widgets can then be installed from its window.

[README.txt](README.txt) covers daily use, updates and removal.

## How updates work

Each widget is one source file. The manager keeps the installed copy beside the program and compares it with the [versions of that file](https://docs.github.com/en/rest/commits/commits#list-commits) on `main`, so no release is needed. An update is built with Windows' own compiler before anything is stopped. If the build fails, or the new version does not stay running, the old one stays. A copy that matches no version on `main` may be newer and is never offered an update.

Whatever is on `main` is what people get when they press Update, so merge there only what is ready.

## Add a widget

Add an entry to [widgets.json](widgets.json). `id` is the name of the program, of its folder under `%LOCALAPPDATA%` and of its start-up entry. `source` is one C# 5 file. `references` can be PresentationCore, PresentationFramework, WindowsBase, System.Xaml and System.Web.Extensions.

Optional: `panel`, with a `name` and an `argument` such as `--characters`. The manager then shows a button that starts the program with that argument, to open a window of its own.
