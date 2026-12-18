; Vireo — Inno Setup installer script
; © 2026 Refora Technologies
;
; Built by build.ps1, which passes the version from src\Vireo\Vireo.csproj (/DAppVersion=…), so the program, the installer
; and the release tag can never disagree.
;
; Installed for the current user only (no administrator prompt), like other browsers' per-user installs: it is what lets
; Vireo update itself quietly in the background. The same AppId upgrades in place, keeping the person's data, which lives
; apart from the program in %LOCALAPPDATA%\Vireo.

#ifndef AppVersion
  #define AppVersion "0.0.0"
#endif

[Setup]
; Never change this: it is how Windows and later installers know this is the same program.
AppId={{3839B579-E5B8-4ED1-AA71-D4EDB0FCB2E2}
AppName=Vireo
AppVersion={#AppVersion}
AppVerName=Vireo {#AppVersion}
AppPublisher=Refora Technologies
AppPublisherURL=https://github.com/refora-technologies/vireo
AppSupportURL=https://github.com/refora-technologies/vireo/issues
AppUpdatesURL=https://github.com/refora-technologies/vireo/releases
AppContact=reforatech@gmail.com
AppCopyright=Copyright (C) 2026 Refora Technologies

; For this user only: %LOCALAPPDATA%\Programs\Vireo. No administrator rights, now or for updates.
PrivilegesRequired=lowest
DefaultDirName={autopf}\Vireo
DisableDirPage=yes
UsePreviousAppDir=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableWelcomePage=no
UninstallDisplayName=Vireo
UninstallDisplayIcon={app}\Vireo.exe

OutputDir=..\out\installer
OutputBaseFilename=VireoSetup
SetupIconFile=..\src\Vireo\Assets\vireo.ico
LicenseFile=..\LICENSE
Compression=lzma2/ultra64
SolidCompression=yes

; Dark, like the browser.
WizardStyle=modern dark
WizardImageFile=images\wizard-202x386.png,images\wizard-269x515.png,images\wizard-336x643.png,images\wizard-430x824.png,images\wizard-534x1022.png
WizardSmallImageFile=images\small-58.png,images\small-77.png,images\small-97.png,images\small-124.png,images\small-159.png

VersionInfoVersion={#AppVersion}
VersionInfoProductVersion={#AppVersion}
VersionInfoProductName=Vireo
VersionInfoCompany=Refora Technologies
VersionInfoDescription=Vireo Setup
VersionInfoCopyright=Copyright (C) 2026 Refora Technologies

ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Windows 10 2004 or later: Vireo draws through Windows' compositor API for desktop windows.
MinVersion=10.0.19041

; A running Vireo (any profile) is closed through the Restart Manager, which lets it save its tabs first. Only Vireo itself:
; the page engine's processes belong to Windows' WebView2 Runtime (and to other programs that use it), not to this install.
; Tell Windows the program's icon may have changed, so Explorer, the Start menu and the taskbar stop showing a cached one.
ChangesAssociations=yes

CloseApplications=force
CloseApplicationsFilter=Vireo.exe
RestartApplications=no

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Messages]
WelcomeLabel2=This will install [name/ver] on your computer.%n%nVireo is a fast, private browser: ads and trackers blocked, no pop-ups, and the videos and files a page plays saved in one click. It is free and open source.%n%nIt installs for you only and needs no administrator rights.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "..\out\publish\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\THIRD-PARTY-NOTICES.txt"; DestDir: "{app}"; Flags: ignoreversion

[InstallDelete]
; Files an older version had that this one does not (assets are replaced whole), the page engine the 1.3.0 test builds
; shipped (Vireo now uses Windows' own), and what the early copy-install left.
Type: filesandordirs; Name: "{app}\Assets"
Type: filesandordirs; Name: "{app}\Engine"
Type: filesandordirs; Name: "{app}\runtimes"
Type: files; Name: "{app}\*.xml"
Type: files; Name: "{app}\*.pdb"

[Icons]
Name: "{autoprograms}\Vireo"; Filename: "{app}\Vireo.exe"; IconFilename: "{app}\Vireo.exe"; Comment: "Browse the web with Vireo"
; The download manager on its own: only the downloader, in the notification area, without the browser.
Name: "{autoprograms}\Vireo Downloads"; Filename: "{app}\Vireo.exe"; Parameters: "--downloads"; IconFilename: "{app}\Assets\downloads.ico"; AppUserModelID: "Vireo.Downloads"; Comment: "Vireo's download manager, without the browser"
Name: "{autodesktop}\Vireo"; Filename: "{app}\Vireo.exe"; IconFilename: "{app}\Vireo.exe"; Comment: "Browse the web with Vireo"; Tasks: desktopicon

[Run]
; Lists Vireo among the browsers Windows offers (the person still chooses the default in Windows Settings).
Filename: "{app}\Vireo.exe"; Parameters: "--register"; Flags: runhidden waituntilterminated; StatusMsg: "Adding Vireo to Windows' list of browsers..."
; Windows keeps shortcut and taskbar icons in a cache; this refreshes it so a new icon shows at once.
Filename: "{sys}\ie4uinit.exe"; Parameters: "-show"; Flags: runhidden waituntilterminated skipifdoesntexist
Filename: "{app}\Vireo.exe"; Description: "Open Vireo"; Flags: nowait postinstall skipifsilent; Check: FirstInstall
; An update started by hand (Setup run while Vireo is installed): no pages, and Vireo opens again by itself, with what was open.
Filename: "{app}\Vireo.exe"; Flags: nowait; Check: ReopenAfterHandUpdate
; An update chosen with "Restart to update": Vireo opens again, with the same tabs.
Filename: "{app}\Vireo.exe"; Parameters: "{param:REOPENARGS}"; Flags: nowait; Check: ReopenAfterUpdate

[UninstallRun]
Filename: "{app}\Vireo.exe"; Parameters: "--unregister"; Flags: runhidden waituntilterminated; RunOnceId: "VireoUnregister"

[UninstallDelete]
Type: filesandordirs; Name: "{app}\Assets"
Type: filesandordirs; Name: "{app}\Engine"
; The app windows' taskbar icons (Services/WebApps.cs keeps them outside AppData, where the taskbar can draw them).
Type: filesandordirs; Name: "{%USERPROFILE}\.vireo\app-icons"
Type: dirifempty; Name: "{%USERPROFILE}\.vireo"
; The Start menu entries Vireo makes for itself after setup: Apps on its own ("Vireo Apps", --widget) and the sites
; installed as apps (their folder).
Type: files; Name: "{autoprograms}\Vireo Apps.lnk"
Type: filesandordirs; Name: "{autoprograms}\Vireo installed apps"

[Code]
const
  WebView2Client = '{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}';
  WebView2Bootstrapper = 'https://go.microsoft.com/fwlink/p/?LinkId=2124703';

var
  WasInstalled: Boolean;
  HandedOver: Boolean;

{ Is Vireo already installed for this user (so this is an update)? Asked once, before anything is copied. }
function InstalledBefore: Boolean;
var
  Key: String;
begin
  Key := 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{3839B579-E5B8-4ED1-AA71-D4EDB0FCB2E2}_is1';
  Result := RegKeyExists(HKCU, Key) or RegKeyExists(HKLM, Key);
end;

function InitializeSetup: Boolean;
begin
  WasInstalled := InstalledBefore;
  Result := True;
  Log(Format('Installed before: %d, silent: %d', [Ord(WasInstalled), Ord(WizardSilent)]));
end;

{ An update run by hand hands over to this same Setup in its quiet mode (only a progress window, as the in-app updater
  does): Vireo is then closed through the Restart Manager without the "close these programs?" page (it saves its tabs
  first) and opened again afterwards (ReopenAfterUpdate). Setup's own process may start Windows' programs but is refused
  ("access denied") when it starts this file itself, so Windows' command line starts it. If that fails, this window
  installs by itself, with no page to click through. }
function HandOverToQuietUpdate: Boolean;
var
  Code: Integer;
begin
  Result := Exec(ExpandConstant('{cmd}'), '/c start "" "' + ExpandConstant('{srcexe}') + '" /SILENT /SUPPRESSMSGBOXES /NORESTART /SP- /CLOSEAPPLICATIONS /REOPEN=1',
    '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0);
  Log(Format('Quiet update started: %d (code %d)', [Ord(Result), Code]));
end;

{ Leaving after handing over is not a cancel: nothing to confirm. }
procedure CancelButtonClick(CurPageID: Integer; var Cancel, Confirm: Boolean);
begin
  if HandedOver then Confirm := False;
end;

function FirstInstall: Boolean;
begin
  Result := not WasInstalled;
end;

function ReopenAfterUpdate: Boolean;
begin
  Result := WizardSilent and (ExpandConstant('{param:REOPEN|0}') = '1');
end;

function ReopenAfterHandUpdate: Boolean;
begin
  Result := WasInstalled and not WizardSilent;
end;

{ An update goes straight to installing: no welcome, licence, choices or last page (the choices made the first time are
  kept). The first install shows every step. }
function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := WasInstalled and ((PageID = wpWelcome) or (PageID = wpLicense) or (PageID = wpSelectTasks) or (PageID = wpReady) or (PageID = wpFinished));
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  { An update shows no page: Inno still shows "Ready to Install" when every page before it was skipped, so that is where
    this one hands over (or, failing that, simply goes on installing). }
  if WasInstalled and not WizardSilent and (CurPageID = wpReady) then
  begin
    if HandOverToQuietUpdate then
    begin
      HandedOver := True;
      PostMessage(WizardForm.Handle, $0010, 0, 0); { WM_CLOSE, once this page change is over (closing inside it is ignored) }
    end
    else
      WizardForm.NextButton.OnClick(WizardForm.NextButton);
    Exit;
  end;
  if WasInstalled and (CurPageID = wpInstalling) then
  begin
    WizardForm.PageNameLabel.Caption := 'Updating Vireo';
    WizardForm.PageDescriptionLabel.Caption := 'Vireo closes, updates, and opens again with what you had open.';
  end;
end;

{ Windows' WebView2 Runtime (Evergreen), wherever Microsoft's installer put it (for the machine, or for this user). }
function WebView2Installed: Boolean;
var
  Version: String;
begin
  Result :=
    (RegQueryStringValue(HKLM, 'SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\' + WebView2Client, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKLM, 'SOFTWARE\Microsoft\EdgeUpdate\Clients\' + WebView2Client, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0')) or
    (RegQueryStringValue(HKCU, 'Software\Microsoft\EdgeUpdate\Clients\' + WebView2Client, 'pv', Version) and (Version <> '') and (Version <> '0.0.0.0'));
end;

{ Windows 11 and up-to-date Windows 10 already have it. Otherwise Microsoft's own small installer fetches it. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Page: TDownloadWizardPage;
  Code: Integer;
begin
  Result := '';
  if WebView2Installed then Exit;
  try
    if not WizardSilent then
    begin
      Page := CreateDownloadPage('Getting the browser engine', 'Vireo uses Microsoft''s WebView2 Runtime, which this computer does not have yet.', nil);
      Page.Clear;
      Page.Add(WebView2Bootstrapper, 'MicrosoftEdgeWebview2Setup.exe', '');
      Page.Show;
      try
        Page.Download;
      finally
        Page.Hide;
      end;
    end
    else
      DownloadTemporaryFile(WebView2Bootstrapper, 'MicrosoftEdgeWebview2Setup.exe', '', nil);
    if not Exec(ExpandConstant('{tmp}\MicrosoftEdgeWebview2Setup.exe'), '/silent /install', '', SW_HIDE, ewWaitUntilTerminated, Code) or not WebView2Installed then
      Result := 'Microsoft''s WebView2 Runtime could not be installed. Connect to the internet and run Setup again, or install it from https://developer.microsoft.com/microsoft-edge/webview2/';
  except
    Result := 'Microsoft''s WebView2 Runtime could not be downloaded. Connect to the internet and run Setup again.';
  end;
end;

{ Closing Vireo first (CloseApplications above) asks it to close and waits for it. A Vireo that did not answer in time,
  such as one left only as the icon by the clock, would still hold its files and the copy would stop with "Access is
  denied". So just before the files are replaced, whatever still runs from the install folder (Vireo, and the processes
  of the engine the 1.3.0 test builds shipped in it) is ended. Only what runs from this install, never another program
  (Windows' own WebView2 Runtime lives elsewhere).
  Vireo is first asked to close the way Windows asks when it shuts down (the Restart Manager): it saves its tabs, clears
  its "running" mark and quits, in a fraction of a second. This step runs before Setup's own request, and ending Vireo
  outright here, as it once did, left the mark behind: every update was then followed by "Vireo closed unexpectedly".
  Only what has not quit within five seconds is ended. }
procedure EndVireoStillRunning;
var
  Script: String;
  Code: Integer;
begin
  Script := ExpandConstant('{tmp}\end-vireo.ps1');
  SaveStringToFile(Script,
    'param([string]$d)' + #13#10 +
    '$d = $d.TrimEnd(''\'') + ''\''' + #13#10 +
    '$mine = { Get-Process Vireo, msedgewebview2 -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($d, [StringComparison]::OrdinalIgnoreCase) } }' + #13#10 +
    '$vireo = { & $mine | Where-Object { $_.ProcessName -eq ''Vireo'' } }' + #13#10 +
    'if (& $vireo) {' + #13#10 +
    '  try {' + #13#10 +
    '    Add-Type -TypeDefinition @"' + #13#10 +
    'using System; using System.Runtime.InteropServices; using System.Text;' + #13#10 +
    'public static class VireoRm {' + #13#10 +
    '  [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] public static extern int RmStartSession(out uint h, int f, StringBuilder key);' + #13#10 +
    '  [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] public static extern int RmRegisterResources(uint h, uint n, string[] files, uint a, IntPtr apps, uint s, string[] svcs);' + #13#10 +
    '  [DllImport("rstrtmgr.dll")] public static extern int RmShutdown(uint h, uint flags, IntPtr cb);' + #13#10 +
    '  [DllImport("rstrtmgr.dll")] public static extern int RmEndSession(uint h);' + #13#10 +
    '}' + #13#10 +
    '"@' + #13#10 +
    '    $h = 0; $k = New-Object Text.StringBuilder 64' + #13#10 +
    '    if ([VireoRm]::RmStartSession([ref]$h, 0, $k) -eq 0) {' + #13#10 +
    '      [void][VireoRm]::RmRegisterResources($h, 1, @($d + ''Vireo.exe''), 0, [IntPtr]::Zero, 0, $null)' + #13#10 +
    '      [void][VireoRm]::RmShutdown($h, 1, [IntPtr]::Zero)' + #13#10 +
    '      [void][VireoRm]::RmEndSession($h)' + #13#10 +
    '    }' + #13#10 +
    '  } catch { }' + #13#10 +
    '  for ($i = 0; $i -lt 20 -and (& $vireo); $i++) { Start-Sleep -Milliseconds 250 }' + #13#10 +
    '}' + #13#10 +
    '& $mine | ForEach-Object { try { $_.Kill(); [void]$_.WaitForExit(5000) } catch { } }' + #13#10, False);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + Script + '" -d "' + ExpandConstant('{app}') + '"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
  Log(Format('Vireo asked to close before the copy (exit %d)', [Code]));
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then EndVireoStillRunning;
end;

{ The program goes; the person's browsing data stays unless they say otherwise (a reinstall then finds it all again). }
{ Before the files go: a Vireo still running (often only as its icons by the clock) is asked to save everything and quit,
  as its own Quit does, and given a few seconds; whatever still runs from the install folder is then ended. Without this
  its files stayed locked: Vireo.exe and a few others were left behind, and Vireo went on running from a half-removed
  folder. }
procedure QuitVireoBeforeRemoving;
var
  Folder: String;
  Code: Integer;
begin
  Exec(ExpandConstant('{app}\Vireo.exe'), '--quit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Folder := ExpandConstant('{app}');
  StringChangeEx(Folder, '''', '''''', True);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "$d = ''' + Folder + '\''; ' +
    '$mine = { Get-Process Vireo, msedgewebview2 -ErrorAction SilentlyContinue | Where-Object { $_.Path -and $_.Path.StartsWith($d, [StringComparison]::OrdinalIgnoreCase) } }; ' +
    'for ($i = 0; $i -lt 40 -and (& $mine); $i++) { Start-Sleep -Milliseconds 250 }; ' +
    '& $mine | ForEach-Object { $_.Kill(); [void]$_.WaitForExit(5000) }"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

{ The shortcuts Vireo itself made outside the Start menu: on the desktop (sites installed as apps, profiles) and pinned to
  the taskbar or Start. Only shortcuts that open this install of Vireo; nothing else is touched. }
procedure RemoveVireoShortcuts;
var
  Folder: String;
  Code: Integer;
begin
  Folder := ExpandConstant('{app}');
  StringChangeEx(Folder, '''', '''''', True);
  Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
    '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "$d = ''' + Folder + '\''; $ws = New-Object -ComObject WScript.Shell; ' +
    '$pins = Join-Path $env:APPDATA ''Microsoft\Internet Explorer\Quick Launch\User Pinned''; ' +
    'foreach ($f in @([Environment]::GetFolderPath(''Desktop''), (Join-Path $pins ''TaskBar''), (Join-Path $pins ''StartMenu''))) { ' +
    'Get-ChildItem -LiteralPath $f -Filter *.lnk -ErrorAction SilentlyContinue | Where-Object { $ws.CreateShortcut($_.FullName).TargetPath.StartsWith($d, [StringComparison]::OrdinalIgnoreCase) } | Remove-Item -Force -ErrorAction SilentlyContinue }"',
    '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

// The program folder, once empty: the engine's helper processes (not Vireo's own files, the shared runtime's) can still be
// finishing with it as their working folder when the uninstaller gets there, which left an empty folder behind. Tried
// again for a few seconds; only ever removed when empty.
procedure RemoveEmptyProgramFolder;
var
  I: Integer;
  Dir: String;
begin
  Dir := ExpandConstant('{app}');
  for I := 1 to 20 do
  begin
    if not DirExists(Dir) then Exit;
    if RemoveDir(Dir) then Exit;
    Sleep(250);
  end;
  Log('The program folder is still there (not empty, or in use): ' + Dir);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Data: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    QuitVireoBeforeRemoving;
    RemoveVireoShortcuts;
    Exit;
  end;
  if CurUninstallStep <> usPostUninstall then Exit;
  RemoveEmptyProgramFolder;
  Data := ExpandConstant('{localappdata}\Vireo');
  if UninstallSilent or not DirExists(Data) then Exit;
  if MsgBox('Also delete your Vireo browsing data from this computer?' + #13#10 + #13#10 +
            'This removes your history, bookmarks, settings, sign-ins and profiles. Your downloaded files are not touched.',
            mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
    DelTree(Data, True, True, True);
end;
