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
DefaultDirName={autopf}\{#MyAppName}-Master
UsePreviousAppDir=yes
;     mode
PrivilegesRequired=admin
; Build info
OutputDir=..\dist
; Keep this list aligned with the installer assets staged by build/.
OutputBaseFilename=pyRevit_{#MyAppVersion}_admin_signed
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

[UninstallRun]
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "ClearCaches"; Parameters: "caches clear --all --force"; Flags: runhidden
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "DetachClones"; Parameters: "detach --all"; Flags: runhidden
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "RemoveMcpServers"; Parameters: "mcp uninstall --all --owned"; Flags: runhidden
Filename: "{app}\bin\pyrevit.exe"; RunOnceId: "RemovePathEntry"; Parameters: "env path remove ""{app}\bin"" --scope=machine"; Flags: runhidden

[Code]
const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#MyAppUUID}_is1';

function FindCurrentUserInstall(var Location: String): Boolean;
begin
  Result := RegQueryStringValue(HKCU, UninstallKey, 'InstallLocation', Location);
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
  if FindCurrentUserInstall(Location) and DirExists(Location) then
    Result := 'pyRevit is already installed for your user account only:' + #13#10 +
      '  ' + RemoveBackslash(Location) + #13#10 + #13#10 +
      'Update it with the per-user installer (pyRevit_<version>_signed.exe), or uninstall it in Windows Settings > Apps before installing pyRevit for all users.';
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

function RunPyRevitCommand(const Params: String; const AsOriginalUser: Boolean): Boolean;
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
  if AsOriginalUser then
    Result := ExecAsOriginalUser(PyRevitExe, Params, ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode)
  else
    Result := Exec(PyRevitExe, Params, ExpandConstant('{app}\bin'), SW_HIDE, ewWaitUntilTerminated, ResultCode);
  if not Result then
    Log('Failed to execute pyrevit ' + Params)
  else if ResultCode <> 0 then
  begin
    Log('pyrevit exited with code ' + IntToStr(ResultCode) + ': ' + Params);
    Result := False;
  end;
end;

procedure RunAdminPostInstallCommands;
begin
  if not RunPyRevitCommand('env path ensure "' + ExpandConstant('{app}\bin') + '" --scope=machine --first', False) then
    SuppressibleMsgBox(
      'pyRevit was installed, but the installer could not register the install folder in the machine PATH environment variable.' + #13#10 + #13#10 +
      'You may need to manually add the following folder to the machine PATH:' + #13#10 +
      '  ' + ExpandConstant('{app}\bin'),
      mbError, MB_OK, MB_OK);
  RunPyRevitCommand('caches clear --all --force', True);
  RunPyRevitCommand('detach --all', True);
  if not RunPyRevitCommand('clones add this master --force', False) then
    SuppressibleMsgBox(
      'The pyRevit admin installer could not register the installed clone (pyrevit clones add).' + #13#10 + #13#10 +
      'Run the following from an elevated command prompt in the install bin folder:' + #13#10 +
      '  pyrevit clones add this master --force',
      mbError, MB_OK, MB_OK);
  if not RunPyRevitCommand('attach master default --installed --allusers', False) then
    SuppressibleMsgBox(
      'The pyRevit admin installer could not attach pyRevit to Revit for all users.' + #13#10 + #13#10 +
      'Run the following from an elevated command prompt in the install bin folder:' + #13#10 +
      '  pyrevit attach master default --installed --allusers',
      mbError, MB_OK, MB_OK);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then
    RunAdminPostInstallCommands;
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
