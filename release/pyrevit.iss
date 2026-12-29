#define MyAppName "pyRevit"
#define MyAppUUID "f2a3da53-6f34-41d5-abbd-389ffa7f4d5f"
#define MyAppVersion "7.0.0.26278"
#define MyAppPublisher "pyRevitLabs"
#define MyAppURL "pyrevitlabs.io"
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
DefaultDirName={userappdata}\{#MyAppName}-Master
UsePreviousAppDir=yes
;     mode
PrivilegesRequired=lowest
; Build info
OutputDir=..\dist
; Keep this list aligned with the installer assets staged by build/.
OutputBaseFilename=pyRevit_{#MyAppVersion}_signed
SetupIconFile=..\bin\pyrevit.ico
Compression=lzma
SolidCompression=yes
DisableWelcomePage=no
WizardStyle=classic
WizardImageFile=.\pyrevit.bmp
WizardSmallImageFile=.\pyrevit-banner.bmp
ArchitecturesInstallIn64BitMode=x64compatible

[Languages]
Name: "english"; MessagesFile: "compiler:Default.isl"

[Components]
Name: "core"; Description: "pyRevit Core Tools"; Types: full compact custom; Flags: fixed
Name: "ext"; Description: "pyRevit Extended Extensions"; Types: full custom
Name: "dev"; Description: "pyRevit Developer Extensions"; Types: custom
Name: "learn"; Description: "pyRevit Tutorials Extension"; Types: custom

[InstallDelete]
Type: filesandordirs; Name: "{app}\bin"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\pyrevitlib"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\site-packages"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\extensions\pyRevitCore.extension"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\extensions\pyRevitTools.extension"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\extensions\pyRevitTags.extension"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\extensions\pyRevitTemplates.extension"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\extensions\pyRevitDevTools.extension"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\extensions\pyRevitDevHooks.extension"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\extensions\pyRevitTutor.extension"; Check: IsUpgradeOfThisInstall
Type: filesandordirs; Name: "{app}\extensions\pyRevitBundlesCreatorExtension.extension"; Check: IsUpgradeOfThisInstall

[Files]
; bin\
Source: "..\bin\*"; DestDir: "{app}\bin"; Flags: ignoreversion recursesubdirs; Components: core dev learn
; extensions
Source: "..\extensions\*"; DestDir: "{app}\extensions"; Flags: ignoreversion; Components: core dev learn
Source: "..\extensions\pyRevitCore.extension\*"; DestDir: "{app}\extensions\pyRevitCore.extension"; Flags: ignoreversion recursesubdirs; Components: core
Source: "..\extensions\pyRevitTools.extension\*"; DestDir: "{app}\extensions\pyRevitTools.extension"; Flags: ignoreversion recursesubdirs; Components: core
Source: "..\extensions\pyRevitTags.extension\*"; DestDir: "{app}\extensions\pyRevitTags.extension"; Flags: ignoreversion recursesubdirs; Components: ext
Source: "..\extensions\pyRevitTemplates.extension\*"; DestDir: "{app}\extensions\pyRevitTemplates.extension"; Flags: ignoreversion recursesubdirs; Components: ext
Source: "..\extensions\pyRevitDevTools.extension\*"; DestDir: "{app}\extensions\pyRevitDevTools.extension"; Flags: ignoreversion recursesubdirs; Components: dev
Source: "..\extensions\pyRevitDevHooks.extension\*"; DestDir: "{app}\extensions\pyRevitDevHooks.extension"; Flags: ignoreversion recursesubdirs; Components: dev
Source: "..\extensions\pyRevitTutor.extension\*"; DestDir: "{app}\extensions\pyRevitTutor.extension"; Flags: ignoreversion recursesubdirs; Components: learn
Source: "..\extensions\pyRevitBundlesCreatorExtension.extension\*"; DestDir: "{app}\extensions\pyRevitBundlesCreatorExtension.extension"; Flags: ignoreversion recursesubdirs; Components: ext
; python libs
Source: "..\pyrevitlib\*"; DestDir: "{app}\pyrevitlib"; Flags: ignoreversion recursesubdirs; Components: core dev learn
; python site_packages
Source: "..\site-packages\*"; DestDir: "{app}\site-packages"; Flags: ignoreversion recursesubdirs; Components: core dev learn
; clone arguments
Source: "..\release\.pyrevitargs"; DestDir: "{app}"; Flags: ignoreversion; Components: core dev learn
Source: "..\pyRevitfile"; DestDir: "{app}"; Flags: ignoreversion; Components: core dev learn

[Run]
Filename: "{app}\bin\pyrevit.exe"; Description: "Clearing caches..."; Parameters: "caches clear --all --force"; Flags: runhidden; Check: not IsAdmin
Filename: "{app}\bin\pyrevit.exe"; Description: "Detach existing clones..."; Parameters: "detach --all"; Flags: runhidden; Check: not IsAdmin
Filename: "{app}\bin\pyrevit.exe"; Description: "Registering this clone..."; Parameters: "clones add this master --force"; Flags: runhidden; Check: not IsAdmin
Filename: "{app}\bin\pyrevit.exe"; Description: "Attaching this clone..."; Parameters: "attach master default --installed"; Flags: runhidden; Check: not IsAdmin
Filename: "{app}\bin\pyrevit.exe"; Description: "Seeding extension defaults..."; Parameters: "configs seedshippeddefaults"; Flags: runhidden; Check: not IsAdmin

[UninstallRun]
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "ClearCaches"; Parameters: "caches clear --all --force"; Flags: runhidden
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "DetachClones"; Parameters: "detach --all"; Flags: runhidden
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "RemoveMcpServers"; Parameters: "mcp uninstall --all --owned"; Flags: runhidden
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "RemovePathEntry"; Parameters: "env path remove ""{app}\bin"" --scope=user"; Flags: runhidden

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#MyAppUUID}_is1';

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
    Result := 'pyRevit is already installed for all users of this computer:' + #13#10 +
      '  ' + RemoveBackslash(Location) + #13#10 + #13#10 +
      'Update it with the all-users installer (pyRevit_<version>_admin_signed.exe), or uninstall it in Windows Settings > Apps before installing pyRevit for your user account only.';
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
  RunPyRevitCommand('caches clear --all --force');
  RunPyRevitCommand('detach --all');
  if not RunPyRevitCommand('clones add this master --force') then
    Log('Elevated install: pyrevit clones add failed for original user');
  if not RunPyRevitCommand('attach master default --installed') then
    Log('Elevated install: pyrevit attach failed for original user');
  if not RunPyRevitCommand('configs seedshippeddefaults') then
    Log('Elevated install: pyrevit configs seedshippeddefaults failed for original user');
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
    'pyRevit was installed, but another pyrevit.exe comes earlier in the PATH environment variable. The "pyrevit" command keeps running that one:' + #13#10 +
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
        'pyRevit was installed, but the installer could not register the install folder in your user PATH environment variable.' + #13#10 + #13#10 +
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
  // .NET 8 for Revit 2025-2026
  Dependency_AddDotNet80;
  Dependency_AddDotNet80Desktop;
  // .NET 10 for Revit 2027+
  Dependency_AddDotNet100;
  Dependency_AddDotNet100Desktop;
  Result := True;
end;
