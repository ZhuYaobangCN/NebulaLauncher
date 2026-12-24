#ifndef RuntimeVersion
  #error RuntimeVersion must be supplied from the pinned runtime metadata.
#endif
#ifndef RuntimeInstallerUrl
  #error RuntimeInstallerUrl must be supplied from the pinned runtime metadata.
#endif
#ifndef RuntimeInstallerSha256
  #error RuntimeInstallerSha256 must be supplied from the pinned runtime metadata.
#endif
#ifndef RuntimeInstallerFileName
  #error RuntimeInstallerFileName must be supplied from the pinned runtime metadata.
#endif

[CustomMessages]
chinesesimplified.RuntimeTitle=准备运行环境
english.RuntimeTitle=Prepare the runtime
chinesesimplified.RuntimeDescription=Microsoft .NET Desktop Runtime {#RuntimeVersion} · x64
english.RuntimeDescription=Microsoft .NET Desktop Runtime {#RuntimeVersion} · x64
chinesesimplified.RuntimePresent=已检测到兼容的 .NET 10 桌面运行时（x64），无需下载。
english.RuntimePresent=A compatible .NET 10 Desktop Runtime (x64) is installed. No download is needed.
chinesesimplified.RuntimeMissing=需要 .NET Desktop Runtime {#RuntimeVersion} 或更新的 10.0 修订版（x64）。点击“安装”后将从 Microsoft 下载并安装，再安装启动器。
english.RuntimeMissing=.NET Desktop Runtime {#RuntimeVersion} or a later 10.0 patch (x64) is required. Clicking Install downloads it from Microsoft and installs it before the launcher.
chinesesimplified.RuntimeInstalling=正在安装 Microsoft .NET Desktop Runtime…
english.RuntimeInstalling=Installing Microsoft .NET Desktop Runtime...
chinesesimplified.RuntimeInstallingDetail=请稍候。运行环境安装完成前，不会替换启动器文件。
english.RuntimeInstallingDetail=Please wait. Launcher files are not replaced until runtime setup finishes.
chinesesimplified.RuntimeCancelled=已取消运行环境下载，启动器文件未更改。可重新点击“安装”重试，或退出安装。
english.RuntimeCancelled=Runtime download was cancelled. Launcher files were not changed. Click Install to retry or cancel Setup.
chinesesimplified.RuntimeDownloadFailed=运行环境下载或校验失败，启动器文件未更改。请检查网络后重试；也可自行安装 Microsoft .NET Desktop Runtime {#RuntimeVersion}（x64），然后重新运行本安装器。
english.RuntimeDownloadFailed=The runtime could not be downloaded or verified. Launcher files were not changed. Check the connection and retry, or install Microsoft .NET Desktop Runtime {#RuntimeVersion} (x64) and rerun Setup.
chinesesimplified.RuntimeInstallFailed=运行环境安装未成功，启动器文件未更改。请解决下方问题后重试，或手动安装 Microsoft .NET Desktop Runtime {#RuntimeVersion}（x64）。
english.RuntimeInstallFailed=Runtime installation failed. Launcher files were not changed. Resolve the error and retry, or install Microsoft .NET Desktop Runtime {#RuntimeVersion} (x64) manually.
chinesesimplified.RuntimeNotDetected=安装后仍未检测到兼容的桌面运行环境，已停止安装启动器。请先重启电脑或修复 Microsoft .NET Desktop Runtime {#RuntimeVersion}（x64），再运行本安装器。
english.RuntimeNotDetected=A compatible desktop runtime was not detected after setup. Launcher installation stopped. Restart Windows or repair Microsoft .NET Desktop Runtime {#RuntimeVersion} (x64), then rerun Setup.
chinesesimplified.RuntimeUninstallMissing=卸载维护程序需要 Microsoft .NET Desktop Runtime {#RuntimeVersion} 或更新的 10.0 修订版（x64）。请先重新运行启动器安装器修复运行环境，再通过系统设置卸载。为保护运行中的程序及用户数据，此处不会跳过维护检查。
english.RuntimeUninstallMissing=The maintenance helper requires Microsoft .NET Desktop Runtime {#RuntimeVersion} or a later 10.0 patch (x64). Rerun the launcher installer to restore the runtime, then uninstall through Windows Settings. The maintenance checks cannot be skipped safely.

[Code]
var
  RuntimeDownloadPage: TDownloadWizardPage;
  RuntimeInstallPage: TOutputMarqueeProgressWizardPage;
  RuntimeRestartRequired: Boolean;

function RuntimeStableVersion(const Value: String; var Major, Minor, Patch: Integer): Boolean;
var
  I, FirstDot, SecondDot: Integer;
begin
  Result := False;
  FirstDot := 0;
  SecondDot := 0;
  for I := 1 to Length(Value) do begin
    if Value[I] = '.' then begin
      if FirstDot = 0 then FirstDot := I
      else if SecondDot = 0 then SecondDot := I
      else Exit;
    end else if (Value[I] < '0') or (Value[I] > '9') then Exit;
  end;
  if (FirstDot <= 1) or (SecondDot <= FirstDot + 1) or (SecondDot >= Length(Value)) then Exit;
  Major := StrToIntDef(Copy(Value, 1, FirstDot - 1), -1);
  Minor := StrToIntDef(Copy(Value, FirstDot + 1, SecondDot - FirstDot - 1), -1);
  Patch := StrToIntDef(Copy(Value, SecondDot + 1, MaxInt), -1);
  Result := (Major >= 0) and (Minor >= 0) and (Patch >= 0);
end;

function RuntimeVersionCompatible(const Value: String): Boolean;
var
  Major, Minor, Patch, RequiredMajor, RequiredMinor, RequiredPatch: Integer;
begin
  Result := False;
  if not RuntimeStableVersion(Value, Major, Minor, Patch) or
      not RuntimeStableVersion('{#RuntimeVersion}', RequiredMajor, RequiredMinor, RequiredPatch) then Exit;
  { Match the application's LatestPatch policy; 11.0 and previews are not substitutes. }
  Result := (Major = RequiredMajor) and (Minor = RequiredMinor) and (Patch >= RequiredPatch);
end;

function RuntimeGetBinaryType(FileName: String; var BinaryType: Cardinal): Boolean;
  external 'GetBinaryTypeW@kernel32.dll stdcall';

function RuntimeHasFramework(const Root, Framework: String; var LatestPatch: Integer): Boolean;
var
  FindRec: TFindRec;
  Folder, LatestVersion: String;
  Major, Minor, Patch: Integer;
begin
  Result := False;
  LatestPatch := -1;
  LatestVersion := '';
  if not FindFirst(AddBackslash(Root) + 'shared\' + Framework + '\*', FindRec) then Exit;
  try
    repeat
      if ((FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0) and RuntimeVersionCompatible(FindRec.Name) then begin
        if RuntimeStableVersion(FindRec.Name, Major, Minor, Patch) and (Patch > LatestPatch) then begin
          LatestPatch := Patch;
          LatestVersion := FindRec.Name;
        end;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
  if LatestVersion = '' then Exit;
  { LatestPatch picks the highest compatible patch; an incomplete newer folder
    must not be hidden by a healthy older installation. }
  Folder := AddBackslash(Root) + 'shared\' + Framework + '\' + LatestVersion + '\';
  if Framework = 'Microsoft.NETCore.App' then
    Result := FileExists(Folder + 'coreclr.dll') and FileExists(Folder + 'hostpolicy.dll') and
      FileExists(Folder + 'System.Private.CoreLib.dll') and FileExists(Folder + 'Microsoft.NETCore.App.deps.json') and
      FileExists(AddBackslash(Root) + 'host\fxr\' + LatestVersion + '\hostfxr.dll')
  else if Framework = 'Microsoft.WindowsDesktop.App' then
    Result := FileExists(Folder + 'PresentationFramework.dll') and FileExists(Folder + 'PresentationCore.dll') and
      FileExists(Folder + 'WindowsBase.dll') and FileExists(Folder + 'Microsoft.WindowsDesktop.App.deps.json') and
      FileExists(Folder + 'Microsoft.WindowsDesktop.App.runtimeconfig.json');
end;

function RuntimeRootCompatible(const Root: String): Boolean;
var
  BinaryType: Cardinal;
  CorePatch, DesktopPatch: Integer;
begin
  Result := False;
  if (Length(Root) < 3) or (Root[2] <> ':') or (Root[3] <> '\') then Exit;
  { This is a read-only native check. Do not launch dotnet or trust PATH / HKCU. }
  if not RuntimeGetBinaryType(AddBackslash(Root) + 'dotnet.exe', BinaryType) or (BinaryType <> 6) then Exit;
  Result := RuntimeHasFramework(Root, 'Microsoft.NETCore.App', CorePatch) and
    RuntimeHasFramework(Root, 'Microsoft.WindowsDesktop.App', DesktopPatch) and (CorePatch >= DesktopPatch);
end;

function NativeDesktopRuntimeInstalled: Boolean;
var
  Root: String;
begin
  { Microsoft registers every architecture in the 32-bit view; x64 here is the
    architecture key, not the registry view. Use the same root as the apphost. }
  if not RegQueryStringValue(HKLM32, 'SOFTWARE\dotnet\Setup\InstalledVersions\x64', 'InstallLocation', Root) then
    Root := ExpandConstant('{pf64}\dotnet');
  Result := RuntimeRootCompatible(Root);
end;

function ValidateDesktopRuntimePayload(const Path: String): Boolean;
begin
  Result := FileExists(Path) and (CompareText(GetSHA256OfFile(Path), '{#RuntimeInstallerSha256}') = 0);
end;

#ifndef RuntimePrerequisiteFixture
function DesktopRuntimeInstalled: Boolean;
begin
  Result := NativeDesktopRuntimeInstalled;
end;

function FetchDesktopRuntime: Boolean;
begin
  RuntimeDownloadPage.Clear;
  RuntimeDownloadPage.Add('{#RuntimeInstallerUrl}', '{#RuntimeInstallerFileName}', '{#RuntimeInstallerSha256}');
  RuntimeDownloadPage.Show;
  try
    try
      RuntimeDownloadPage.Download;
      Result := True;
    except
      if RuntimeDownloadPage.AbortedByUser then Result := False
      else RaiseException(GetExceptionMessage);
    end;
  finally
    RuntimeDownloadPage.Hide;
  end;
end;

function ExecuteDesktopRuntime(var ResultCode: Integer): Boolean;
var
  Path: String;
begin
  Path := ExpandConstant('{tmp}\{#RuntimeInstallerFileName}');
  { Recheck immediately before execution; the pinned payload was also signature
    verified against Microsoft by the release build script. }
  if not ValidateDesktopRuntimePayload(Path) then
    RaiseException('The downloaded runtime does not match its pinned SHA-256.');
  RuntimeInstallPage.SetText(CustomMessage('RuntimeInstalling'), CustomMessage('RuntimeInstallingDetail'));
  RuntimeInstallPage.Show;
  try
    RuntimeInstallPage.Animate;
    Result := Exec(Path, '/install /quiet /norestart', ExpandConstant('{tmp}'),
      SW_HIDE, ewWaitUntilTerminated, ResultCode);
  finally
    RuntimeInstallPage.Hide;
  end;
end;
#endif

procedure InitializeRuntimePrerequisite;
begin
  RuntimeDownloadPage := CreateDownloadPage(CustomMessage('RuntimeTitle'), CustomMessage('RuntimeDescription'), nil);
  RuntimeDownloadPage.ShowBaseNameInsteadOfUrl := True;
  RuntimeInstallPage := CreateOutputMarqueeProgressPage(CustomMessage('RuntimeTitle'), CustomMessage('RuntimeDescription'));
end;

function RuntimeReadySummary: String;
begin
  if DesktopRuntimeInstalled then Result := CustomMessage('RuntimePresent')
  else Result := CustomMessage('RuntimeMissing');
end;

function EnsureDesktopRuntime(var NeedsRestart: Boolean): String;
var
  ResultCode: Integer;
begin
  Result := '';
  { Always re-read: a previous attempt, another installer or repair may have
    changed the shared runtime after the Ready page was rendered. }
  if DesktopRuntimeInstalled then Exit;
  try
    if not FetchDesktopRuntime then begin
      Result := CustomMessage('RuntimeCancelled');
      Exit;
    end;
  except
    Log('Runtime download/verification failed: ' + GetExceptionMessage);
    Result := CustomMessage('RuntimeDownloadFailed') + #13#10#13#10 + GetExceptionMessage;
    Exit;
  end;
  try
    if not ExecuteDesktopRuntime(ResultCode) then begin
      Result := CustomMessage('RuntimeInstallFailed') + #13#10 + SysErrorMessage(ResultCode);
      Exit;
    end;
  except
    Log('Runtime execution failed: ' + GetExceptionMessage);
    Result := CustomMessage('RuntimeInstallFailed') + #13#10#13#10 + GetExceptionMessage;
    Exit;
  end;
  if (ResultCode <> 0) and (ResultCode <> 3010) then begin
    Result := CustomMessage('RuntimeInstallFailed') + #13#10 + 'Exit code: ' + IntToStr(ResultCode);
    Exit;
  end;
  RuntimeRestartRequired := RuntimeRestartRequired or (ResultCode = 3010);
  if not DesktopRuntimeInstalled then begin
    { Do not proceed to a framework-dependent maintenance guard on faith. }
    Result := CustomMessage('RuntimeNotDetected');
    { No automatic restart path: the user can reboot and restart Setup. }
    Exit;
  end;
end;
