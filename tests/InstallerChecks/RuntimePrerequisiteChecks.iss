; Runs the production runtime policy with fixture download/install operations.
; No files are installed, no registry values are written, and no runtime is run.
#define RuntimePrerequisiteFixture

[Setup]
AppName=Nebula runtime prerequisite checks
AppVersion=1.0
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
OutputDir={#FixtureOutput}
OutputBaseFilename=runtime-prerequisite-checks
SetupLogging=yes
DisableStartupPrompt=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Code]
var
  Installed, InstallMakesAvailable, FetchCancelled, FetchThrows, ExecuteThrows, ExecuteSucceeds: Boolean;
  FetchCount, ExecuteCount, DetectionCount, ExitCode, Assertions: Integer;
  Report: String;

function DesktopRuntimeInstalled: Boolean;
begin
  DetectionCount := DetectionCount + 1;
  Result := Installed;
end;

function FetchDesktopRuntime: Boolean;
begin
  FetchCount := FetchCount + 1;
  if FetchThrows then RaiseException('Fixture download or integrity failure');
  Result := not FetchCancelled;
end;

function ExecuteDesktopRuntime(var ResultCode: Integer): Boolean;
begin
  ExecuteCount := ExecuteCount + 1;
  if ExecuteThrows then RaiseException('Fixture payload execution failure');
  ResultCode := ExitCode;
  if ExecuteSucceeds and InstallMakesAvailable then Installed := True;
  Result := ExecuteSucceeds;
end;

#include "..\..\packaging\windows\RuntimePrerequisite.iss"

[Code]
procedure Check(Condition: Boolean; const Name: String);
begin
  if not Condition then RaiseException('FAIL: ' + Name);
  Assertions := Assertions + 1;
  Report := Report + 'PASS: ' + Name + #13#10;
end;

procedure ResetScenario;
begin
  Installed := False;
  InstallMakesAvailable := True;
  FetchCancelled := False;
  FetchThrows := False;
  ExecuteThrows := False;
  ExecuteSucceeds := True;
  FetchCount := 0;
  ExecuteCount := 0;
  DetectionCount := 0;
  ExitCode := 0;
  RuntimeRestartRequired := False;
end;

procedure WriteFixtureFile(const Path: String);
begin
  if not ForceDirectories(ExtractFileDir(Path)) or not SaveStringToFile(Path, 'fixture', False) then
    RaiseException('Could not create isolated fixture data');
end;

function FixturePatchVersion(Offset: Integer): String;
var
  Major, Minor, Patch: Integer;
begin
  if not RuntimeStableVersion('{#RuntimeVersion}', Major, Minor, Patch) or
      (Offset < -1) or (Offset > 1) then
    RaiseException('Invalid fixture minimum runtime version or patch offset');
  if ((Offset < 0) and (Patch = 0)) or ((Offset > 0) and (Patch = 2147483647)) then
    RaiseException('Fixture minimum requires representable neighboring patches');
  Result := IntToStr(Major) + '.' + IntToStr(Minor) + '.' + IntToStr(Patch + Offset);
end;

procedure CreateFramework(const Root, Version: String; Desktop: Boolean);
var
  Folder: String;
begin
  if Desktop then begin
    Folder := AddBackslash(Root) + 'shared\Microsoft.WindowsDesktop.App\' + Version + '\';
    WriteFixtureFile(Folder + 'PresentationFramework.dll');
    WriteFixtureFile(Folder + 'PresentationCore.dll');
    WriteFixtureFile(Folder + 'WindowsBase.dll');
    WriteFixtureFile(Folder + 'Microsoft.WindowsDesktop.App.deps.json');
    WriteFixtureFile(Folder + 'Microsoft.WindowsDesktop.App.runtimeconfig.json');
  end else begin
    Folder := AddBackslash(Root) + 'shared\Microsoft.NETCore.App\' + Version + '\';
    WriteFixtureFile(Folder + 'coreclr.dll');
    WriteFixtureFile(Folder + 'hostpolicy.dll');
    WriteFixtureFile(Folder + 'System.Private.CoreLib.dll');
    WriteFixtureFile(Folder + 'Microsoft.NETCore.App.deps.json');
    WriteFixtureFile(AddBackslash(Root) + 'host\fxr\' + Version + '\hostfxr.dll');
  end;
end;

procedure CheckNativeDetection;
var
  Root, MachineRoot, ProbeHost, Payload, TempRoot, NewerPatch: String;
begin
  NewerPatch := FixturePatchVersion(1);
  TempRoot := ExpandConstant('{param:FixtureRoot}');
  Check(TempRoot <> '', 'fixture root supplied');
  Root := AddBackslash(TempRoot) + 'runtime';
  Check(ForceDirectories(Root), 'isolated runtime root prepared');
  Check(not RuntimeRootCompatible(Root), 'missing dotnet host rejected');
  ProbeHost := ExpandConstant('{param:X64Host}');
  Check(FileCopy(ProbeHost, AddBackslash(Root) + 'dotnet.exe', False), 'x64 fixture host copied without execution');
  Check(not RuntimeRootCompatible(Root), 'host alone does not satisfy Desktop Runtime');
  CreateFramework(Root, '{#RuntimeVersion}', False);
  Check(not RuntimeRootCompatible(Root), 'core runtime alone rejected');
  CreateFramework(Root, FixturePatchVersion(-1), True);
  Check(not RuntimeRootCompatible(Root), 'older desktop patch rejected');
  CreateFramework(Root, '11.0.0', True);
  Check(not RuntimeRootCompatible(Root), 'different major desktop runtime rejected');
  CreateFramework(Root, '{#RuntimeVersion}', True);
  Check(RuntimeRootCompatible(Root), 'compatible core and desktop frameworks accepted');
  Check(DeleteFile(AddBackslash(Root) + 'shared\Microsoft.WindowsDesktop.App\{#RuntimeVersion}\PresentationCore.dll'),
    'fixture desktop file removed');
  Check(not RuntimeRootCompatible(Root), 'partial desktop runtime rejected');
  CreateFramework(Root, '{#RuntimeVersion}', True);
  CreateFramework(Root, NewerPatch, True);
  Check(not RuntimeRootCompatible(Root), 'newer Desktop patch cannot use older Core runtime');
  CreateFramework(Root, NewerPatch, False);
  Check(RuntimeRootCompatible(Root), 'matching newer Core and Desktop patch accepted');
  Check(DeleteFile(AddBackslash(Root) + 'shared\Microsoft.WindowsDesktop.App\' + NewerPatch + '\PresentationCore.dll'),
    'newer fixture desktop file removed');
  Check(not RuntimeRootCompatible(Root), 'partial newest Desktop cannot fall back to healthy old patch');
  CreateFramework(Root, NewerPatch, True);
  Check(FileCopy(ExpandConstant('{syswow64}\notepad.exe'), AddBackslash(Root) + 'dotnet.exe', False),
    'x86 fixture host copied without execution');
  Check(not RuntimeRootCompatible(Root), 'x86 host rejected despite compatible folder names');
  Check(not RuntimeRootCompatible('\\server\share\dotnet'), 'network root rejected');
  Check(not RuntimeRootCompatible('relative\dotnet'), 'relative root rejected');
  if not RegQueryStringValue(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', MachineRoot) then
    MachineRoot := ExpandConstant('{pf64}\dotnet');
  Check(NativeDesktopRuntimeInstalled = RuntimeRootCompatible(MachineRoot),
    'read-only native lookup uses x64 architecture in 32-bit registry view');
  Payload := ExpandConstant('{param:RuntimePayload}');
  Check(ValidateDesktopRuntimePayload(Payload), 'pinned Microsoft payload SHA-256 accepted without execution');
  WriteFixtureFile(AddBackslash(TempRoot) + 'invalid-runtime.exe');
  Check(not ValidateDesktopRuntimePayload(AddBackslash(TempRoot) + 'invalid-runtime.exe'),
    'modified runtime payload rejected before execution');
  Check(not ValidateDesktopRuntimePayload(AddBackslash(TempRoot) + 'missing.exe'),
    'missing runtime payload rejected');
end;

procedure CheckPolicy;
var
  Error: String;
  Restart: Boolean;
begin
  Check(RuntimeVersionCompatible('{#RuntimeVersion}'), 'minimum runtime patch accepted');
  Check(RuntimeVersionCompatible(FixturePatchVersion(1)), 'later patch accepted');
  Check(not RuntimeVersionCompatible(FixturePatchVersion(-1)), 'lower patch rejected');
  Check(not RuntimeVersionCompatible('11.0.0'), 'major roll-forward rejected');
  Check(not RuntimeVersionCompatible('10.1.0'), 'minor roll-forward rejected');
  Check(not RuntimeVersionCompatible('{#RuntimeVersion}-preview.1'), 'preview rejected');
  Check(not RuntimeVersionCompatible('10.0'), 'incomplete version rejected');
  Check(not RuntimeVersionCompatible('{#RuntimeVersion}.1'), 'four-component version rejected');
  Check(not RuntimeVersionCompatible('10.-1.13'), 'negative version rejected');
  Check(not RuntimeVersionCompatible('10.0.999999999999999'), 'overflow version rejected');
  Check(not RuntimeVersionCompatible(''), 'empty version rejected');
  Restart := False;
  ResetScenario;
  Installed := True;
  Check(RuntimeReadySummary = CustomMessage('RuntimePresent'), 'installed summary avoids download request');
  Error := EnsureDesktopRuntime(Restart);
  Check((Error = '') and (FetchCount = 0) and (ExecuteCount = 0), 'existing compatible runtime skips all installation');
  ResetScenario;
  Check(RuntimeReadySummary = CustomMessage('RuntimeMissing'), 'missing runtime explained before installation');
  Error := EnsureDesktopRuntime(Restart);
  Check((Error = '') and (FetchCount = 1) and (ExecuteCount = 1) and (DetectionCount >= 2),
    'missing runtime downloads installs and redetects');
  Check(not RuntimeRestartRequired and not Restart, 'successful installation does not force restart');
  ResetScenario;
  FetchCancelled := True;
  Error := EnsureDesktopRuntime(Restart);
  Check((Error = CustomMessage('RuntimeCancelled')) and (ExecuteCount = 0), 'cancelled download cannot execute runtime');
  FetchCancelled := False;
  Error := EnsureDesktopRuntime(Restart);
  Check((Error = '') and (FetchCount = 2) and (ExecuteCount = 1), 'cancelled download can retry');
  ResetScenario;
  FetchThrows := True;
  Error := EnsureDesktopRuntime(Restart);
  Check((Pos(CustomMessage('RuntimeDownloadFailed'), Error) = 1) and (ExecuteCount = 0),
    'download or integrity failure blocks installer handoff');
  ResetScenario;
  ExecuteSucceeds := False;
  ExitCode := 5;
  Error := EnsureDesktopRuntime(Restart);
  Check(Pos(CustomMessage('RuntimeInstallFailed'), Error) = 1, 'runtime process creation failure blocks handoff');
  ResetScenario;
  ExecuteThrows := True;
  Error := EnsureDesktopRuntime(Restart);
  Check(Pos(CustomMessage('RuntimeInstallFailed'), Error) = 1, 'runtime execution exception blocks handoff');
  ResetScenario;
  ExitCode := 1603;
  Error := EnsureDesktopRuntime(Restart);
  Check((Pos(CustomMessage('RuntimeInstallFailed'), Error) = 1) and (Pos('1603', Error) > 0),
    'failed runtime exit code reported and blocks handoff');
  ResetScenario;
  ExitCode := 3010;
  Error := EnsureDesktopRuntime(Restart);
  Check((Error = '') and RuntimeRestartRequired and not Restart,
    '3010 records a deferred restart only after compatible redetection');
  ResetScenario;
  InstallMakesAvailable := False;
  Error := EnsureDesktopRuntime(Restart);
  Check(Error = CustomMessage('RuntimeNotDetected'), 'successful exit without compatible runtime blocks helper execution');
  ResetScenario;
  InstallMakesAvailable := False;
  ExitCode := 3010;
  Error := EnsureDesktopRuntime(Restart);
  Check((Error = CustomMessage('RuntimeNotDetected')) and RuntimeRestartRequired and not Restart,
    '3010 without runtime asks for repair instead of invoking helper or rebooting');
end;

function InitializeSetup: Boolean;
var
  ReportPath: String;
begin
  Result := False;
  ReportPath := ExpandConstant('{param:Report}');
  try
    CheckPolicy;
    CheckNativeDetection;
    Report := Report + 'PASS: ' + IntToStr(Assertions) + ' assertions; no runtime executed, installed or removed.' + #13#10;
  except
    Report := Report + GetExceptionMessage + #13#10;
  end;
  if not SaveStringToFile(ReportPath, Report, False) then
    RaiseException('Could not save fixture report');
end;
