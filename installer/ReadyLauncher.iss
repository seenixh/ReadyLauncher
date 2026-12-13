; Ready Launcher's installer (Inno Setup 6). Made by release.ps1, which passes the version and the files:
;   ISCC /DAppVersion=2.4.0 /DSourceExe=..\bin\ReadyLauncher.exe /O<folder> /F<file name> installer\ReadyLauncher.iss
; It installs for the current Windows account only (no administrator needed), in %LOCALAPPDATA%\Programs\Ready Launcher,
; with a Start menu shortcut (and a desktop one if wanted). The icons, notes and settings stay in %APPDATA%\ReadyLauncher,
; where every non-portable copy keeps them, so uninstalling leaves them; "Start with Windows" is Ready Launcher's own
; setting, and uninstalling removes its startup entry if it starts this copy. A running Ready Launcher is asked to close
; first (ReadyLauncher.exe --exit: it saves everything and closes); one from before 2.6 has to be closed by hand.
; Updates: an installed copy downloads the new installer and runs it with /UPDATE=auto (nothing shown; the launcher comes
; back out of sight), /UPDATE=click (its progress shown; the launcher comes back) or /UPDATE=exit (nothing shown, as the
; launcher closes; it isn't started again, unless a copy started meanwhile had to be closed), and /UPDATEPID=<its process
; ID>: the installer waits for that process to end before it puts anything in. The launcher is started again whether or
; not the update went in, and it tells by its own version.
; /DTestBuild makes a copy for testing the installer itself: another name and ID, its startup entry in a test key, and
; no closing of a running Ready Launcher (/DTestMutex puts that back).

#ifndef AppVersion
  #error Pass the version: /DAppVersion=2.4.0
#endif
#ifndef SourceExe
  #define SourceExe "..\bin\ReadyLauncher.exe"
#endif

#define ExeName "ReadyLauncher.exe"
#if !defined(TestBuild) || defined(TestMutex)
  #define Mutex "Local\ReadyLauncher.SingleInstance"
#else
  #define Mutex "Local\ReadyLauncher.InstallerTest.NotUsed"
#endif
#ifdef TestBuild
  #define AppId "{{4F1C2E0A-9B7D-4C1E-8A55-0D3E6B2F7A91}"
  #define AppName "Ready Launcher Test"
  #define RunKey "Software\ReadyLauncherInstallerTest\Run"
#else
  #define AppId "{{28B8C198-7081-4A52-AAB8-7B5DE8F74E03}"
  #define AppName "Ready Launcher"
  #define RunKey "Software\Microsoft\Windows\CurrentVersion\Run"
#endif

[Setup]
AppId={#AppId}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=seenixh
AppPublisherURL=https://github.com/seenixh/ReadyLauncher
AppSupportURL=https://github.com/seenixh/ReadyLauncher/issues
AppUpdatesURL=https://github.com/seenixh/ReadyLauncher/releases
AppCopyright=seenixh
VersionInfoVersion={#AppVersion}
; The name an update checks before it runs a downloaded installer (the test installer's too).
VersionInfoProductName=Ready Launcher
VersionInfoDescription={#AppName} Setup
; For this Windows account only: {autopf} is %LOCALAPPDATA%\Programs, and there's no administrator prompt.
PrivilegesRequired=lowest
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
DisableReadyPage=yes
MinVersion=10.0
WizardStyle=modern
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\ReadyLauncher.exe
UninstallDisplayName={#AppName}
Compression=lzma2/max
SolidCompression=yes
; Ready Launcher runs one copy at a time: Setup and the uninstaller ask a running one to close first (see PrepareToInstall
; and InitializeUninstall below; an AppMutex here would stop an update that starts while the launcher is still closing).
CloseApplications=yes
RestartApplications=no

[Tasks]
Name: "desktopicon"; Description: "Put a shortcut on the desktop"; Flags: unchecked

[Files]
Source: "{#SourceExe}"; DestDir: "{app}"; DestName: "{#ExeName}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\ReadyLauncher.exe"; Comment: "An always-on-top app launcher (Ctrl + Alt + L opens or hides it)"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\ReadyLauncher.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\ReadyLauncher.exe"; Description: "Start {#AppName} now"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; What Check for updates leaves after swapping in a new version (it goes the next time Ready Launcher starts).
Type: files; Name: "{app}\ReadyLauncher.exe.old"

[Code]
var
  UpdateMode: String;    // /UPDATE=auto, click or exit: run by the launcher's own update (see the top)
  ClosedACopy: Boolean;  // a running copy had to be asked to close

function InitializeSetup(): Boolean;
begin
  UpdateMode := Lowercase(ExpandConstant('{param:UPDATE|}'));
  Result := True;
end;

// An update: the launcher comes back when the installer is done, whether or not the update went in (it can tell by its
// version), unless it was closed on purpose. A silent install that had to close a running copy starts it again too.
procedure DeinitializeSetup;
var
  Args: String;
  Code: Integer;
begin
  if UpdateMode = 'auto' then Args := '--background --updated --silent'
  else if UpdateMode = 'click' then Args := '--updated'
  else if (UpdateMode = 'exit') and ClosedACopy then Args := '--background --updated'
  else if (UpdateMode = '') and ClosedACopy and WizardSilent then Args := '--background'
  else exit;
  try
    Exec(ExpandConstant('{app}\{#ExeName}'), Args, ExpandConstant('{app}'), SW_SHOWNORMAL, ewNoWait, Code);
  except
  end;
end;

// Asks a running Ready Launcher to close (it saves everything first) and waits up to 15 seconds for it to go. True once
// none is running. Exe is a ReadyLauncher.exe that knows --exit (2.6 or later); it passes the request on.
function CloseRunningCopy(Exe: String): Boolean;
var
  Code, I: Integer;
begin
  Result := not CheckForMutexes('{#Mutex}');
  if Result or (Exe = '') then exit;
  Exec(Exe, '--exit', '', SW_HIDE, ewWaitUntilTerminated, Code);
  for I := 1 to 30 do
  begin
    if not CheckForMutexes('{#Mutex}') then
    begin
      Sleep(500);  // a moment for the process itself to end after it lets go of the lock
      Result := True;
      exit;
    end;
    Sleep(500);
  end;
end;

function OpenProcess(dwDesiredAccess: Longword; bInheritHandle: Bool; dwProcessId: Longword): Longword;
external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(hHandle: Longword; dwMilliseconds: Longword): Longword;
external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(hObject: Longword): Bool;
external 'CloseHandle@kernel32.dll stdcall';

// An update: the launcher that started it closes right away; wait up to 30 seconds for it to be gone.
procedure WaitForUpdatingCopy;
var
  Pid, H: Longword;
begin
  Pid := StrToIntDef(ExpandConstant('{param:UPDATEPID|0}'), 0);
  if Pid = 0 then exit;
  H := OpenProcess($00100000, False, Pid);  // SYNCHRONIZE
  if H = 0 then exit;                       // gone already
  WaitForSingleObject(H, 30000);
  CloseHandle(H);
end;

// Installing over a running copy: close it first. The new ReadyLauncher.exe (unpacked to a temporary folder) passes the
// request on to the running copy; one from before 2.6 doesn't know it, and is closed by hand.
function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if UpdateMode <> '' then WaitForUpdatingCopy;
  if not CheckForMutexes('{#Mutex}') then exit;
  ExtractTemporaryFile('{#ExeName}');
  while not CloseRunningCopy(ExpandConstant('{tmp}\{#ExeName}')) do
    if SuppressibleMsgBox('Ready Launcher is still running. Right-click its icon in the notification area and choose Exit, then click Retry.',
                          mbInformation, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := 'Ready Launcher is still running. Right-click its icon in the notification area, choose Exit, then run this installer again.';
      exit;
    end;
  ClosedACopy := True;
end;

function InitializeUninstall(): Boolean;
begin
  Result := CloseRunningCopy(ExpandConstant('{app}\{#ExeName}'));
  while not Result do
  begin
    if SuppressibleMsgBox('Ready Launcher is still running. Right-click its icon in the notification area and choose Exit, then click Retry.',
                          mbInformation, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then exit;
    Result := CloseRunningCopy(ExpandConstant('{app}\{#ExeName}'));
  end;
end;

// Uninstalling: the startup entry goes too, if it starts this copy (one that starts another copy is left alone).
procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Command: String;
begin
  if CurUninstallStep = usUninstall then
    if RegQueryStringValue(HKCU, '{#RunKey}', 'ReadyLauncher', Command) then
      if Pos(Lowercase(ExpandConstant('{app}\ReadyLauncher.exe')), Lowercase(Command)) > 0 then
        RegDeleteValue(HKCU, '{#RunKey}', 'ReadyLauncher');
end;
