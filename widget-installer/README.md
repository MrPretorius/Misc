# Installer

`WidgetSetup.exe` installs the [widget manager](../widget-manager) and the widgets you tick. It needs no administrator rights. It is made for Windows 11. Windows 10 from version 1903 has what it needs, but it has not been tried there.

![The two pages of the installer](docs/preview.png)

## Install

1. Download `WidgetSetup.exe` from the [newest release](https://github.com/MrPretorius/Misc/releases/latest) and run it.
2. If Windows says "Windows protected your PC", choose **More info**, then **Run anyway**. The program is not signed, so [Windows does not know its maker](https://learn.microsoft.com/windows/apps/package-and-deploy/smartscreen-reputation).
3. Tick your widgets and click **Install**.

Updates come through the widget manager. If a widget on the PC is another version than the one in the installer, the installer leaves it alone, because it may be newer.

## Remove

Settings, Apps, Installed apps, **Desktop Widgets**, Uninstall. This removes the manager and all its widgets, including ones the manager added later. It asks whether to delete the settings too.

## Build

On Linux with `dotnet-sdk-8.0`, `wine`, `curl` and `unzip`, run `./build.sh`. The result is in `out/`. It downloads [Inno Setup](https://jrsoftware.org/isinfo.php) 7.1.1 and Microsoft's .NET Framework reference assemblies from nuget.org and checks them against fixed checksums.

A new widget needs a line in each section of [WidgetSetup.iss](WidgetSetup.iss), `[Code]` included, and a `build` line in [build.sh](build.sh). Without that it can still be installed from the widget manager.
