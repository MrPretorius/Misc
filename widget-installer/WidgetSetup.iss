; WidgetSetup.exe: installs the widget manager and the widgets you tick, for the current user only.
; Built with Inno Setup 7 (https://jrsoftware.org/isinfo.php) by build.sh, which passes:
;   Version   the date of the build
;   Repo      the folder that holds the widgets' source folders
;   Programs  the folder with the built programs
;
; The widget manager stays in charge of updates. It tells versions apart by the source copy beside each
; program, so every program is installed together with the source it was built from.

#ifndef Version
  #error Run build.sh, which passes Version, Repo and Programs
#endif
#define Page "https://github.com/MrPretorius/Misc"
#define ManagerSource Repo + "\widget-manager\WidgetManager.cs"
#define PerformanceSource Repo + "\analog-performance-widget\AnalogPerformance.cs"
#define UsageSource Repo + "\analog-usage-widget\AnalogUsage.cs"
#define ShimejiSource Repo + "\desktop-shimeji\DesktopShimeji.cs"
#define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"

[Setup]
AppId={{6E0C1B52-6B0E-4C0B-9A57-2F4B7D1E8C36}
AppName=Desktop Widgets
AppVersion={#Version}
AppVerName=Desktop Widgets
AppPublisher=MrPretorius
AppPublisherURL={#Page}
AppSupportURL={#Page}/issues
VersionInfoVersion={#Version}
VersionInfoDescription=Desktop Widgets setup
; No administrator rights: everything goes to the user's own folders.
PrivilegesRequired=lowest
MinVersion=10.0
DefaultDirName={localappdata}\WidgetManager
DisableDirPage=yes
DisableProgramGroupPage=yes
; Leaves one page of choices, with the Install button on it.
DisableWelcomePage=yes
DisableReadyPage=yes
; Running widgets are ended below. They save every change at once, so nothing is lost.
CloseApplications=no
UninstallDisplayName=Desktop Widgets
UninstallDisplayIcon={app}\WidgetManager.ico
SetupIconFile={#Repo}\widget-manager\WidgetManager.ico
WizardStyle=modern
WizardImageFile=side.png
WizardSmallImageFile=small.png
Compression=lzma2/max
SolidCompression=yes
OutputBaseFilename=WidgetSetup

[Messages]
WizardSelectTasks=Choose your widgets
SelectTasksDesc=You can add or remove widgets later in the widget manager.
SelectTasksLabel2=Tick what you want, then click Install.
FinishedHeadingLabel=Your widgets are ready
FinishedLabel=The widgets you chose are on your desktop. Right-click a widget for its options.%n%nUse Widget Manager to start, stop, add, update or remove them.
FinishedLabelNoIcons=The widgets you chose are on your desktop. Right-click a widget for its options.%n%nUse Widget Manager to start, stop, add, update or remove them.
ConfirmUninstall=Remove the widget manager and all its widgets from this PC?

[Tasks]
Name: "performance"; Description: "PC performance gauges: processor, memory and network"; GroupDescription: "Widgets:"
Name: "shimeji"; Description: "Shimeji characters: they walk, climb and talk"; GroupDescription: "Widgets:"
Name: "usage"; Description: "Claude usage gauges: session and weekly limits"; GroupDescription: "Widgets:"; Check: HasClaudeCode
Name: "usagewithout"; Description: "Claude usage gauges (they need Claude Code, which was not found)"; GroupDescription: "Widgets:"; Flags: unchecked; Check: not HasClaudeCode
Name: "startup"; Description: "Start these widgets with Windows"; GroupDescription: "Options:"
Name: "desktopicon"; Description: "Put a Widget Manager icon on the desktop"; GroupDescription: "Options:"

[Dirs]
Name: "{app}"; Flags: uninsalwaysuninstall

[Files]
Source: "{#Programs}\WidgetManager.exe"; DestDir: "{app}"; Flags: ignoreversion; Check: Wanted('WidgetManager')
Source: "{#ManagerSource}"; DestDir: "{app}"; Flags: ignoreversion; Check: Wanted('WidgetManager')
Source: "{#Repo}\widget-manager\WidgetManager.ico"; DestDir: "{app}"; Flags: ignoreversion
; The manager replaces this list with the newest one from GitHub.
Source: "{#Repo}\widget-manager\widgets.json"; DestDir: "{app}"; Flags: ignoreversion onlyifdoesntexist
Source: "{#Programs}\AnalogPerformance.exe"; DestDir: "{localappdata}\AnalogPerformance"; Flags: ignoreversion; Tasks: performance; Check: Wanted('AnalogPerformance')
Source: "{#PerformanceSource}"; DestDir: "{localappdata}\AnalogPerformance"; Flags: ignoreversion; Tasks: performance; Check: Wanted('AnalogPerformance')
Source: "{#Programs}\AnalogUsage.exe"; DestDir: "{localappdata}\AnalogUsage"; Flags: ignoreversion; Tasks: usage usagewithout; Check: Wanted('AnalogUsage')
Source: "{#UsageSource}"; DestDir: "{localappdata}\AnalogUsage"; Flags: ignoreversion; Tasks: usage usagewithout; Check: Wanted('AnalogUsage')
Source: "{#Programs}\DesktopShimeji.exe"; DestDir: "{localappdata}\DesktopShimeji"; Flags: ignoreversion; Tasks: shimeji; Check: Wanted('DesktopShimeji')
Source: "{#ShimejiSource}"; DestDir: "{localappdata}\DesktopShimeji"; Flags: ignoreversion; Tasks: shimeji; Check: Wanted('DesktopShimeji')

[Icons]
Name: "{userprograms}\Widget Manager"; Filename: "{app}\WidgetManager.exe"; WorkingDir: "{app}"; IconFilename: "{app}\WidgetManager.ico"
Name: "{userdesktop}\Widget Manager"; Filename: "{app}\WidgetManager.exe"; WorkingDir: "{app}"; IconFilename: "{app}\WidgetManager.ico"; Tasks: desktopicon

[Registry]
; The same entries that the widgets' own menus and the manager switch on and off.
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "AnalogPerformance"; ValueData: """{localappdata}\AnalogPerformance\AnalogPerformance.exe"""; Tasks: performance and startup
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "AnalogUsage"; ValueData: """{localappdata}\AnalogUsage\AnalogUsage.exe"""; Tasks: (usage or usagewithout) and startup
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "DesktopShimeji"; ValueData: """{localappdata}\DesktopShimeji\DesktopShimeji.exe"""; Tasks: shimeji and startup

[Run]
; A widget that already runs ignores a second start.
Filename: "{localappdata}\AnalogPerformance\AnalogPerformance.exe"; WorkingDir: "{localappdata}\AnalogPerformance"; Flags: nowait; Tasks: performance
Filename: "{localappdata}\AnalogUsage\AnalogUsage.exe"; WorkingDir: "{localappdata}\AnalogUsage"; Flags: nowait; Tasks: usage usagewithout
Filename: "{localappdata}\DesktopShimeji\DesktopShimeji.exe"; WorkingDir: "{localappdata}\DesktopShimeji"; Flags: nowait; Tasks: shimeji
Filename: "{app}\WidgetManager.exe"; WorkingDir: "{app}"; Description: "Open Widget Manager"; Flags: nowait postinstall skipifsilent

[Code]
var
  Kept: TStringList;            // programs on this PC that setup leaves as they are

function FolderOf(Id: String): String;
begin
  Result := ExpandConstant('{localappdata}\') + Id;
end;

// ---- install

// The usage gauges read their numbers through Claude Code.
function HasClaudeCode: Boolean;
begin
  Result := DirExists(ExpandConstant('{%USERPROFILE}\.claude')) or
            (FileSearch('claude.exe', GetEnv('PATH')) <> '') or (FileSearch('claude.cmd', GetEnv('PATH')) <> '');
end;

// An installed program with a different source may be newer than this setup, or changed by its owner.
// It stays, and the manager offers the update if there is one.
procedure Compare(Id, Sha256: String);
var
  Program_, Source: String;
begin
  Program_ := FolderOf(Id) + '\' + Id + '.exe';
  Source := FolderOf(Id) + '\' + Id + '.cs';
  if FileExists(Program_) and FileExists(Source) then
    if CompareText(GetSHA256OfFile(Source), Sha256) <> 0 then
    begin
      Log(Id + ' is another version than the one in this setup, so it stays.');
      Kept.Add(Id);
    end;
end;

function Wanted(Id: String): Boolean;
begin
  Result := Kept.IndexOf(Id) < 0;
end;

procedure EndProgram(Id: String);
var
  Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/f /im ' + Id + '.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = wpSelectTasks then WizardForm.NextButton.Caption := SetupMessage(msgButtonInstall);
end;

// The last moment before files are copied.
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Ended: Boolean;
begin
  Kept.Clear;
  Compare('WidgetManager', '{#GetSHA256OfFile(ManagerSource)}');
  Compare('AnalogPerformance', '{#GetSHA256OfFile(PerformanceSource)}');
  Compare('AnalogUsage', '{#GetSHA256OfFile(UsageSource)}');
  Compare('DesktopShimeji', '{#GetSHA256OfFile(ShimejiSource)}');

  // Only what is about to be replaced has to stop.
  Ended := False;
  if Wanted('WidgetManager') and FileExists(FolderOf('WidgetManager') + '\WidgetManager.exe') then
    begin EndProgram('WidgetManager'); Ended := True; end;
  if WizardIsTaskSelected('performance') and Wanted('AnalogPerformance') and FileExists(FolderOf('AnalogPerformance') + '\AnalogPerformance.exe') then
    begin EndProgram('AnalogPerformance'); Ended := True; end;
  if (WizardIsTaskSelected('usage') or WizardIsTaskSelected('usagewithout')) and Wanted('AnalogUsage') and FileExists(FolderOf('AnalogUsage') + '\AnalogUsage.exe') then
    begin EndProgram('AnalogUsage'); Ended := True; end;
  if WizardIsTaskSelected('shimeji') and Wanted('DesktopShimeji') and FileExists(FolderOf('DesktopShimeji') + '\DesktopShimeji.exe') then
    begin EndProgram('DesktopShimeji'); Ended := True; end;
  if Ended then Sleep(1000);          // Windows frees the files a moment later
  Result := '';
end;

function InitializeSetup: Boolean;
begin
  Kept := TStringList.Create;
  // Part of Windows 11, and of Windows 10 since version 1903.
  Result := IsDotNetInstalled(net48, 0);
  if not Result then
    SuppressibleMsgBox('The widgets need .NET Framework 4.8 or later. Install it from'#13#10 +
      'https://dotnet.microsoft.com/download/dotnet-framework'#13#10'and run this setup again.', mbError, MB_OK, IDOK);
end;

// ---- uninstall

// Ids become paths, so only plain ones count. The manager has the same rule.
function GoodId(Id: String): Boolean;
var
  I: Integer;
begin
  Result := (Length(Id) > 0) and (Length(Id) <= 41);
  for I := 1 to Length(Id) do
    if Pos(Lowercase(Id[I]), 'abcdefghijklmnopqrstuvwxyz0123456789') = 0 then Result := False;
end;

// The widgets of this setup, and those that the manager has added since: they are in its list.
procedure ListWidgets(Ids: TStringList);
var
  Text: AnsiString;
  Rest, Id: String;
  At_: Integer;
begin
  Ids.Add('AnalogPerformance');
  Ids.Add('AnalogUsage');
  Ids.Add('DesktopShimeji');
  if not LoadStringFromFile(ExpandConstant('{app}\widgets.json'), Text) then Exit;
  Rest := String(Text);
  At_ := Pos('"id"', Rest);
  while At_ > 0 do
  begin
    Delete(Rest, 1, At_ + 3);
    Delete(Rest, 1, Pos('"', Rest));
    Id := Copy(Rest, 1, Pos('"', Rest) - 1);
    if GoodId(Id) and (CompareText(Id, 'WidgetManager') <> 0) and (Ids.IndexOf(Id) < 0) then Ids.Add(Id);
    At_ := Pos('"id"', Rest);
  end;
end;

procedure RemoveProgram(Id: String);
var
  Start: String;
begin
  Start := FolderOf(Id) + '\' + Id;
  DeleteFile(Start + '.exe');
  DeleteFile(Start + '.cs');
  DeleteFile(Start + '.previous.exe');
  DeleteFile(Start + '.previous.cs');
  DelTree(FolderOf(Id) + '\update', True, True, True);
  RegDeleteValue(HKCU, '{#RunKey}', Id);
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  Ids, Found: TStringList;
  I, Code: Integer;
  Everything: Boolean;
begin
  if Step <> usUninstall then Exit;
  Ids := TStringList.Create;
  Found := TStringList.Create;
  ListWidgets(Ids);
  // A folder counts only if it holds, or held, one of the widgets.
  for I := 0 to Ids.Count - 1 do
    if FileExists(FolderOf(Ids[I]) + '\' + Ids[I] + '.exe') or FileExists(FolderOf(Ids[I]) + '\settings.ini') then Found.Add(Ids[I]);

  Everything := SuppressibleMsgBox('Also delete the settings?'#13#10#13#10 +
    'These are the places, sizes and styles of the widgets, added characters and saved AI keys. Choose No to find them again after a later install.',
    mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES;

  EndProgram('WidgetManager');
  for I := 0 to Found.Count - 1 do EndProgram(Found[I]);
  Sleep(1000);                        // Windows frees the files a moment later
  RemoveProgram('WidgetManager');
  for I := 0 to Found.Count - 1 do
  begin
    RemoveProgram(Found[I]);
    if Everything then DelTree(FolderOf(Found[I]), True, True, True)
    else RemoveDir(FolderOf(Found[I]));          // only if it is empty
  end;
  DeleteFile(ExpandConstant('{app}\widgets.json'));
  if Everything then
  begin
    DeleteFile(ExpandConstant('{app}\settings.ini'));
    if Found.IndexOf('DesktopShimeji') >= 0 then
    begin
      Exec(ExpandConstant('{sys}\cmdkey.exe'), '/delete:DesktopShimeji/claude', '', SW_HIDE, ewWaitUntilTerminated, Code);
      Exec(ExpandConstant('{sys}\cmdkey.exe'), '/delete:DesktopShimeji/openai', '', SW_HIDE, ewWaitUntilTerminated, Code);
      Exec(ExpandConstant('{sys}\cmdkey.exe'), '/delete:DesktopShimeji/gemini', '', SW_HIDE, ewWaitUntilTerminated, Code);
    end;
  end;
  Ids.Free;
  Found.Free;
end;
