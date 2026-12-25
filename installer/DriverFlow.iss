; Inno Setup 6.3 or later. Build it with build\publish.ps1, which passes AppVersion and Source.
#ifndef AppVersion
  #error Run build\publish.ps1 instead of compiling this file directly.
#endif

[Setup]
; Never change AppId. Updates and uninstall depend on it.
AppId={{6E1B0C1D-6C1F-4F0B-9B0B-7D0C5B8E2A41}
AppName=DriverFlow
AppVersion={#AppVersion}
AppVerName=DriverFlow {#AppVersion}
AppPublisher=DriverFlow
VersionInfoVersion={#AppVersion}
; The helper runs only from a folder that needs administrator rights to change, so the folder is fixed.
DefaultDirName={autopf}\DriverFlow
DisableDirPage=yes
UsePreviousAppDir=no
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.22000
AppMutex=DriverFlow.App.Running
CloseApplications=yes
RestartApplications=no
SetupIconFile=..\src\DriverFlow.App\Assets\DriverFlow.ico
UninstallDisplayIcon={app}\DriverFlow.App.exe
UninstallDisplayName=DriverFlow
OutputBaseFilename=DriverFlow-{#AppVersion}-setup
Compression=lzma2
SolidCompression=yes
LZMAUseSeparateProcess=yes
LZMANumBlockThreads=4
WizardStyle=modern

[Tasks]
Name: desktopicon; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[InstallDelete]
; An older runtime must not stay behind after an update.
Type: filesandordirs; Name: "{app}\runtime"

[Files]
Source: "{#Source}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\DriverFlow"; Filename: "{app}\DriverFlow.App.exe"
Name: "{autodesktop}\DriverFlow"; Filename: "{app}\DriverFlow.App.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\DriverFlow.App.exe"; Description: "{cm:LaunchProgram,DriverFlow}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
; The optional weekly scan is a Task Scheduler entry that people switch on in Settings.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; \
  Parameters: "-NoProfile -NonInteractive -Command ""Get-ScheduledTask -TaskPath '\' -TaskName 'DriverFlow weekly scan *' -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false"""; \
  Flags: runhidden; RunOnceId: "WeeklyScan"

[Code]
// Drivers stay installed. Settings and backups are kept unless the person chooses otherwise.
procedure OfferToDelete(const Folder, Question: String);
begin
  if DirExists(Folder) then
    if SuppressibleMsgBox(Question, mbConfirmation, MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then
      DelTree(Folder, True, True, True);
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usPostUninstall then
  begin
    OfferToDelete(ExpandConstant('{localappdata}\DriverFlow'), 'Delete your DriverFlow settings and history too?');
    OfferToDelete(ExpandConstant('{commonappdata}\DriverFlow'), 'Delete all driver backups made with DriverFlow too? This cannot be undone.');
  end;
end;
