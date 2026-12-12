#ifndef ReleaseVersion
  #define ReleaseVersion "0.1.0"
#endif
#ifndef PublishDir
  #error PublishDir must point to the self-contained Windows publish directory.
#endif
#ifndef PackageDir
  #error PackageDir must point to the installer output directory.
#endif

[Setup]
AppId={{A4ABF6D7-C90A-49F8-A960-2BDFAF0782E5}
AppName=TimeTrace
AppVersion={#ReleaseVersion}
DefaultDirName={code:DefaultInstallDir}
UsePreviousAppDir=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
DisableProgramGroupPage=yes
SetupIconFile=..\src\TimeTrace.Desktop\Assets\TimeTrace.ico
UninstallDisplayIcon={app}\TimeTrace.Desktop.exe
OutputDir={#PackageDir}
OutputBaseFilename=TimeTrace-{#ReleaseVersion}-win-x64-Setup
CloseApplications=yes
CloseApplicationsFilter=TimeTrace.Desktop.exe
RestartApplications=no
Compression=lzma2
SolidCompression=yes
WizardStyle=modern

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\docs\quick-start.md"; DestDir: "{app}\docs"; Flags: ignoreversion
Source: "..\docs\privacy.md"; DestDir: "{app}\docs"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\TimeTrace"; Filename: "{app}\TimeTrace.Desktop.exe"; WorkingDir: "{app}"

[Run]
Filename: "{app}\TimeTrace.Desktop.exe"; Description: "Open TimeTrace"; Flags: nowait postinstall skipifsilent runasoriginaluser

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{A4ABF6D7-C90A-49F8-A960-2BDFAF0782E5}_is1';
  DriveLetters = 'ABCDEFGHIJKLMNOPQRSTUVWXYZ';
  FixedDrive = 3;

function GetDriveType(Root: String): Cardinal;
  external 'GetDriveTypeW@kernel32.dll stdcall';

function IsTimeTraceDirectory(const Dir: String): Boolean;
var
  Version: String;
begin
  Result := False;
  if Dir <> '' then
    Result := FileExists(AddBackslash(Dir) + 'TimeTrace.Desktop.dll') and
      GetVersionNumbersString(AddBackslash(Dir) + 'TimeTrace.Desktop.exe', Version);
end;

function ReadRegisteredDir(Root: Integer; var Dir: String): Boolean;
begin
  Result := RegQueryStringValue(Root, UninstallKey, 'InstallLocation', Dir) and IsTimeTraceDirectory(Dir);
  if not Result then
    Result := RegQueryStringValue(Root, UninstallKey, 'Inno Setup: App Path', Dir) and IsTimeTraceDirectory(Dir);
end;

function DefaultInstallDir(Param: String): String;
var
  Index: Integer;
  Root, Dir, Found: String;
begin
  if ReadRegisteredDir(HKLM64, Dir) or ReadRegisteredDir(HKLM32, Dir) or
     ReadRegisteredDir(HKCU64, Dir) or ReadRegisteredDir(HKCU32, Dir) then
  begin
    Result := Dir;
    Exit;
  end;

  Result := ExpandConstant('{autopf}\TimeTrace');
  if IsTimeTraceDirectory(Result) then
    Exit;

  { Recover an unregistered installation in the conventional Program Files folder on another fixed drive. }
  Found := '';
  for Index := 1 to Length(DriveLetters) do
  begin
    Root := DriveLetters[Index] + ':\';
    Dir := Root + 'Program Files\TimeTrace';
    if (GetDriveType(Root) = FixedDrive) and (CompareText(Dir, Result) <> 0) and IsTimeTraceDirectory(Dir) then
    begin
      if Found <> '' then
        Exit;
      Found := Dir;
    end;
  end;
  if Found <> '' then
    Result := Found;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, Command, DataDir: string;
  ErrorCode: Integer;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  if RegQueryStringValue(HKCU, RunKey, 'TimeTrace', Command) and
    (CompareText(Command, ExpandConstant('"{app}\TimeTrace.Desktop.exe"')) = 0) then
    RegDeleteValue(HKCU, RunKey, 'TimeTrace');

  DataDir := ExpandConstant('{localappdata}\TimeTrace');
  if not UninstallSilent and DirExists(DataDir) then
    if MsgBox('Your activity history, reports, settings and Windows credentials were kept.' + #13#10 +
      'Open the TimeTrace data folder to review or remove the files yourself?',
      mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      ShellExec('open', DataDir, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;
