WIDGET MANAGER (Windows 11)

A panel on the desktop that starts, stops, installs, updates and removes the
widgets in github.com/MrPretorius/Misc. It updates itself the same way.

SETUP
Extract this folder, then double-click install.cmd. It builds
WidgetManager.exe with the compiler that ships with Windows and starts it.
No administrator rights are needed.
If Windows warns about a downloaded file: right-click the zip,
Properties, Unblock, then extract it again.
If Smart App Control is on, Windows may block a program you built yourself.

USE
Drag the panel to move it. Hold Ctrl and turn the mouse wheel to resize it.
The lever starts and stops a widget.
More shows what an update brings, start with Windows, and remove.
More, on the Widget manager line, also has keep above other windows and close.
Closed it, or lost it behind windows? Double-click the Widget Manager icon on
the desktop (also in the Start menu): it comes to the front for ten seconds.
Style and size of the gauges stay in their own right-click menu.

LAMPS
Green:  running.
Grey:   stopped or not installed.
Amber:  an update is waiting.

UPDATES
The manager compares each installed widget with the main branch on GitHub:
when it starts, every 6 hours, and when you press Check now. Nothing is
installed until you press Update or Install.
An update is built first. Only then is the widget stopped and replaced. If the
new version cannot be built or does not stay running, the old one stays.
Places, sizes and styles are kept, also when you remove a widget.
"Version not recorded": installed before versions were kept. Update once.
"Differs from GitHub":  your copy is none of the versions there, so
it may be newer. It is not offered an update; Replace is under More.
Updates are the code on the main branch, built on this PC. Whoever can change
that branch decides what an update contains.

WHAT IT SENDS
Plain requests to api.github.com and raw.githubusercontent.com, without
signing in. GitHub allows 60 list requests an hour without sign-in; one check
uses one for each widget.

ADDING A WIDGET
Add an entry to widgets.json on the main branch: id (also the name of the
program and its folder), name, about, source and the libraries it is built
with. It then shows in the panel as Not installed.

SOURCES
List of changes: https://docs.github.com/en/rest/commits/commits#list-commits
Request limit:   https://docs.github.com/en/rest/using-the-rest-api/rate-limits-for-the-rest-api

REMOVE
Run uninstall.cmd. The widgets stay.
