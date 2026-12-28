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
DisableDirPage=no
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
Source: "Test-ProtectedInstallPath.ps1"; Flags: dontcopy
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
  InstallPathVariable = 'TIMETRACE_INSTALL_PATH_CHECK';

var
  PreviousInstallDir: String;

function SetEnvironmentVariable(Name, Value: String): Boolean;
  external 'SetEnvironmentVariableW@kernel32.dll stdcall';

function IsProtectedInstallPath(const Dir: String): Boolean;
var
  ResultCode: Integer;
  Script: String;
begin
  Result := False;
  Script := ExpandConstant('{tmp}\Test-ProtectedInstallPath.ps1');
  if not FileExists(Script) then
    ExtractTemporaryFile('Test-ProtectedInstallPath.ps1');
  if not SetEnvironmentVariable(InstallPathVariable, Dir) then
    Exit;
  try
    Result := Exec(ExpandConstant('{sys}\WindowsPowerShell\v1.0\powershell.exe'),
      '-NoProfile -NonInteractive -ExecutionPolicy Bypass -File "' + Script + '"',
      ExpandConstant('{sys}'), SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0);
  finally
    SetEnvironmentVariable(InstallPathVariable, '');
  end;
end;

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
  Result := RegQueryStringValue(Root, UninstallKey, 'InstallLocation', Dir) and
    IsTimeTraceDirectory(Dir);
  if not Result then
    Result := RegQueryStringValue(Root, UninstallKey, 'Inno Setup: App Path', Dir) and
      IsTimeTraceDirectory(Dir);
end;

procedure InitializeWizard;
var
  Dir: String;
begin
  if ReadRegisteredDir(HKLM64, Dir) or ReadRegisteredDir(HKLM32, Dir) then
    PreviousInstallDir := RemoveBackslashUnlessRoot(Dir);
end;

function DefaultInstallDir(Param: String): String;
var
  Dir: String;
begin
  if ReadRegisteredDir(HKLM64, Dir) or ReadRegisteredDir(HKLM32, Dir) then
  begin
    Result := RemoveBackslashUnlessRoot(Dir);
    Exit;
  end;
  Result := ExpandConstant('{autopf}\TimeTrace');
end;

function InstallPathError: String;
begin
  Result := '';
  if not IsProtectedInstallPath(WizardDirValue) then
  begin
    if (PreviousInstallDir <> '') and
      (CompareText(RemoveBackslashUnlessRoot(WizardDirValue), PreviousInstallDir) = 0) then
      Result := 'TimeTrace is already installed in "' + PreviousInstallDir + '". ' +
        'Setup could not verify that this folder is protected from changes by standard users. ' +
        'Ask an administrator to check the permissions of this folder and its parent folders before upgrading in place.'
    else
      Result := 'Select a protected folder on a local fixed drive, such as the default TimeTrace folder in Program Files.';
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Error: String;
begin
  Result := True;
  if (CurPageID <> wpSelectDir) or WizardSilent then
    Exit;
  Error := InstallPathError;
  if Error <> '' then
  begin
    MsgBox(Error, mbError, MB_OK);
    Result := False;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := InstallPathError;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  RunKey, Command: string;
begin
  if CurUninstallStep <> usPostUninstall then
    Exit;

  RunKey := 'Software\Microsoft\Windows\CurrentVersion\Run';
  if RegQueryStringValue(HKCU, RunKey, 'TimeTrace', Command) and
    (CompareText(Command, ExpandConstant('"{app}\TimeTrace.Desktop.exe"')) = 0) then
    RegDeleteValue(HKCU, RunKey, 'TimeTrace');

  if not UninstallSilent then
    MsgBox('Your activity history, reports, settings and Windows credentials were kept.' + #13#10 +
      'Review the TimeTrace data folder from your own Windows account: %LOCALAPPDATA%\TimeTrace.',
      mbInformation, MB_OK);
end;
