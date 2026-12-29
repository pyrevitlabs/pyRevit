#define MyAppName "pyRevit CLI"
#define MyAppUUID "9557b432-cf79-4ece-91cf-b8f996c88b47"
#define FullAppUUID "f2a3da53-6f34-41d5-abbd-389ffa7f4d5f"
#define MyAppVersion "7.0.0.26278"
#define MyAppPublisher "pyRevitLabs"
#define MyAppURL "pyrevitlabs.io"
#define MyAppExeName "pyrevit.exe"
#include "CodeDependencies.iss"

[Setup]
; App information
AppId={#MyAppUUID}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
VersionInfoVersion={#MyAppVersion}
AppPublisher={#MyAppPublisher}
AppPublisherURL={#MyAppURL}
AppSupportURL={#MyAppURL}
AppUpdatesURL={#MyAppURL}
AppCopyright=Copyright © 2014-2026 pyRevitLabs.io
LicenseFile=..\LICENSE.txt
; Installer
DefaultGroupName={#MyAppName}
DisableDirPage=auto
DisableStartupPrompt=yes
DisableProgramGroupPage=yes
ChangesEnvironment=yes
;     path
DefaultDirName={autopf}\{#MyAppName}
UsePreviousAppDir=yes
;     mode
PrivilegesRequired=lowest
; Build info
OutputDir=..\dist
; Keep this list aligned with the installer assets staged by build/.
OutputBaseFilename=pyRevit_CLI_{#MyAppVersion}_signed
SetupIconFile=..\release\bin-assets\pyrevit_cli.ico
Compression=lzma
SolidCompression=yes
DisableWelcomePage=no
WizardStyle=classic
WizardImageFile=.\pyrevit-cli.bmp
WizardSmallImageFile=.\pyrevit-banner.bmp
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[InstallDelete]
Type: filesandordirs; Name: "{app}\bin"; Check: IsUpgradeOfThisInstall

[Files]
; bin\
Source: "..\bin\*"; DestDir: "{app}\bin"; Flags: ignoreversion
Source: "..\bin\runtimes\*"; DestDir: "{app}\bin\runtimes"; Flags: ignoreversion recursesubdirs

[Run]
Filename: "{app}\bin\pyrevit.exe"; Description: "Clearing caches..."; Parameters: "caches clear --all --force"; Flags: runhidden; Check: not IsAdmin and not FullInstallRegistered
Filename: "{app}\bin\pyrevit.exe"; Description: "Detach existing clones..."; Parameters: "detach --all"; Flags: runhidden; Check: not IsAdmin and not FullInstallRegistered

[UninstallRun]
Filename: "{sys}\cmd.exe"; RunOnceId: "ClearCaches"; Parameters: "/c exit 0"; Flags: runhidden
Filename: "{sys}\cmd.exe"; RunOnceId: "DetachClones"; Parameters: "/c exit 0"; Flags: runhidden
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "RemoveMcpServers"; Parameters: "mcp uninstall --all --owned"; Flags: runhidden
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "RemovePathEntry"; Parameters: "env path remove ""{app}\bin"" --scope=user"; Flags: runhidden

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#MyAppUUID}_is1';
  FullInstallUninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#FullAppUUID}_is1';

function FullInstallRegistered: Boolean;
begin
  Result := RegKeyExists(HKCU, FullInstallUninstallKey) or RegKeyExists(HKLM32, FullInstallUninstallKey);
  if not Result and IsWin64 then
    Result := RegKeyExists(HKLM64, FullInstallUninstallKey);
end;

function FindAllUsersInstall(var Location: String): Boolean;
begin
  Result := RegQueryStringValue(HKLM32, UninstallKey, 'InstallLocation', Location);
  if not Result and IsWin64 then
    Result := RegQueryStringValue(HKLM64, UninstallKey, 'InstallLocation', Location);
end;

function IsUpgradeOfThisInstall: Boolean;
var
  Location: String;
begin
  Result := RegQueryStringValue(HKA, UninstallKey, 'InstallLocation', Location)
    and SameText(RemoveBackslash(Location), RemoveBackslash(ExpandConstant('{app}')));
end;

function OtherInstallModeMessage: String;
var
  Location: String;
begin
  Result := '';
  if FindAllUsersInstall(Location) and DirExists(Location) then
    Result := 'pyRevit CLI is already installed for all users of this computer:' + #13#10 +
      '  ' + RemoveBackslash(Location) + #13#10 + #13#10 +
      'Update it with the all-users installer (pyRevit_CLI_<version>_admin_signed.exe), or uninstall it in Windows Settings > Apps before installing pyRevit CLI for your user account only.';
end;

function RefuseOtherInstallMode: Boolean;
var
  Message: String;
begin
  Message := OtherInstallModeMessage;
  Result := Message <> '';
  if not Result then
    Exit;
  Log(Message);
  if not WizardSilent then
    SuppressibleMsgBox(Message, mbError, MB_OK, MB_OK);
end;

<event('PrepareToInstall')>
function RefuseOtherInstallModeBeforeCopy(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if WizardSilent then
    Exit;
  Result := OtherInstallModeMessage;
  if Result <> '' then
    Log(Result);
end;

<event('CurStepChanged')>
procedure RefuseOtherInstallModeSilently(CurStep: TSetupStep);
var
  Message: String;
begin
  if (CurStep <> ssInstall) or not WizardSilent then
    Exit;
  Message := OtherInstallModeMessage;
  if Message = '' then
    Exit;
  Log(Message);
  Abort;
end;

function RunPyRevitCommand(const Params: String): Boolean;
var
  ResultCode: Integer;
  PyRevitExe: String;
begin
  Result := False;
  PyRevitExe := ExpandConstant('{app}\bin\pyrevit.exe');
  if not FileExists(PyRevitExe) then
  begin
    Log('pyrevit.exe not found: ' + PyRevitExe);
    Exit;
  end;
  Result := ExecAsOriginalUser(PyRevitExe, Params, ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if not Result then
    Log('Failed to execute pyrevit ' + Params)
  else if ResultCode <> 0 then
  begin
    Log('pyrevit exited with code ' + IntToStr(ResultCode) + ': ' + Params);
    Result := False;
  end;
end;

procedure RunElevatedUserPostInstallCommands;
begin
  if FullInstallRegistered then
    Exit;
  RunPyRevitCommand('caches clear --all --force');
  RunPyRevitCommand('detach --all');
end;

<event('CurUninstallStepChanged')>
procedure ResetExistingSetupBeforeUninstall(CurUninstallStep: TUninstallStep);
var
  ResultCode: Integer;
  PyRevitExe: String;
begin
  if (CurUninstallStep <> usUninstall) or FullInstallRegistered then
    Exit;
  PyRevitExe := ExpandConstant('{app}\bin\pyrevit.exe');
  Exec(PyRevitExe, 'caches clear --all --force', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
  Exec(PyRevitExe, 'detach --all', '', SW_HIDE, ewWaitUntilTerminated, ResultCode);
end;

function FindShadowingPyRevitExe: String;
var
  ResultCode: Integer;
  Output: TExecOutput;
  PyRevitExe: String;
begin
  Result := '';
  PyRevitExe := ExpandConstant('{app}\bin\pyrevit.exe');
  if not ExecAndCaptureOutput(PyRevitExe, 'env path which', ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode, Output) then
  begin
    Log('Failed to execute pyrevit env path which');
    Exit;
  end;
  if (ResultCode <> 0) or (GetArrayLength(Output.StdOut) = 0) then
    Exit;
  if CompareText(Trim(Output.StdOut[0]), PyRevitExe) <> 0 then
    Result := Trim(Output.StdOut[0]);
end;

procedure WarnIfShadowedOnPath;
var
  ShadowingExe: String;
begin
  ShadowingExe := FindShadowingPyRevitExe;
  if ShadowingExe = '' then
    Exit;
  Log('Another pyrevit.exe precedes this install on PATH: ' + ShadowingExe);
  SuppressibleMsgBox(
    'pyRevit CLI was installed, but another pyrevit.exe comes earlier in the PATH environment variable. The "pyrevit" command keeps running that one:' + #13#10 +
    '  ' + ShadowingExe + #13#10 + #13#10 +
    'Update or uninstall that installation, or run this one by its full path:' + #13#10 +
    '  ' + ExpandConstant('{app}\bin\pyrevit.exe'),
    mbError, MB_OK, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
  begin
    if not RunPyRevitCommand('env path ensure "' + ExpandConstant('{app}\bin') + '" --scope=user --first') then
      SuppressibleMsgBox(
        'pyRevit CLI was installed, but the installer could not register the install folder in your user PATH environment variable.' + #13#10 + #13#10 +
        'You may need to manually add the following folder to your user PATH:' + #13#10 +
        '  ' + ExpandConstant('{app}\bin'),
        mbError, MB_OK, MB_OK)
    else
      WarnIfShadowedOnPath;
    if IsAdmin then
      RunElevatedUserPostInstallCommands;
  end;
end;

function InitializeSetup: Boolean;
begin
  if RefuseOtherInstallMode then
  begin
    Result := False;
    Exit;
  end;
  // WebView2 Runtime for the output window renderer
  Dependency_AddWebView2;
  Dependency_AddDotNet80;
  Dependency_AddDotNet80Desktop;
  Result := True;
end;
