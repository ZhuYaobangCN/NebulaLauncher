#ifndef AppSource
  #error AppSource must identify the verified application candidate directory.
#endif
#ifndef MaintenanceSource
  #error MaintenanceSource must identify the verified standalone maintenance executable.
#endif
#ifndef InstallerOutput
  #error InstallerOutput must identify the isolated installer output directory.
#endif
#ifndef AppVersion
  #error AppVersion must be provided by the installer build script.
#endif
#ifndef NumericVersion
  #error NumericVersion must be provided by the installer build script.
#endif
#define ProductId "66D5BDF7-A82D-4682-B84D-667EBB6C5421"
#define LauncherExe "NebulaLauncher.App.exe"
#define MaintenanceExe "NebulaLauncher.Maintenance.exe"
#define MarkerName "nebula-installation.ini"

[Setup]
AppId={{{#ProductId}}
AppName=Nebula Launcher
AppVersion={#AppVersion}
AppVerName=Nebula Launcher {#AppVersion}
AppPublisher=EterMory
VersionInfoVersion={#NumericVersion}
VersionInfoProductVersion={#NumericVersion}
VersionInfoProductTextVersion={#AppVersion}
VersionInfoDescription=Nebula Launcher installer
DefaultDirName={autopf64}\Nebula Launcher
DefaultGroupName=Nebula Launcher
DisableDirPage=no
DisableProgramGroupPage=yes
UsePreviousAppDir=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
MinVersion=10.0.22000
WizardStyle=modern light
DisableWelcomePage=no
WizardImageFile=assets\wizard-sidebar.png
WizardSmallImageFile=assets\wizard-mark.png
SetupIconFile=..\..\src\NebulaLauncher.App\Assets\nebula.ico
UninstallDisplayIcon={app}\{#LauncherExe}
OutputDir={#InstallerOutput}
OutputBaseFilename=NebulaLauncher-{#AppVersion}-win-x64-setup
Compression=lzma2/max
SolidCompression=yes
CloseApplications=no
RestartApplications=no
SetupMutex=Global\NebulaLauncher-Installer-{#ProductId}
Uninstallable=yes
UninstallLogMode=append
SignedUninstaller=no
TimeStampsInUTC=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "compiler:Languages\ChineseSimplified.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[LangOptions]
chinesesimplified.DialogFontName=Microsoft YaHei UI
chinesesimplified.DialogFontSize=10
chinesesimplified.WelcomeFontName=Microsoft YaHei UI
chinesesimplified.WelcomeFontSize=15
english.DialogFontName=Segoe UI
english.DialogFontSize=10

[CustomMessages]
chinesesimplified.DesktopIcon=创建桌面快捷方式
english.DesktopIcon=Create a desktop shortcut
chinesesimplified.UninstallEntry=卸载 Nebula Launcher
english.UninstallEntry=Uninstall Nebula Launcher
chinesesimplified.LaunchAfterSetup=打开 Nebula Launcher
english.LaunchAfterSetup=Open Nebula Launcher
chinesesimplified.InvalidDirectory=此目录不适合安装。请选择本机的独立文件夹，避开系统目录、磁盘根目录和目录链接。
english.InvalidDirectory=Choose a separate local folder outside Windows, drive roots and directory links.
chinesesimplified.UnrecognizedDirectory=所选文件夹已有其他内容，或安装标记无法核对。请选择空文件夹。
english.UnrecognizedDirectory=The selected folder is not empty or its installation marker cannot be verified. Choose an empty folder.
chinesesimplified.FixedUpgradeDirectory=升级必须使用原安装目录。若要迁移，请先通过维护入口卸载，并选择保留用户数据。
english.FixedUpgradeDirectory=Upgrade in the existing installation folder. To move it, uninstall through the maintenance entry and choose to preserve user data first.
chinesesimplified.DowngradeBlocked=已安装版本更新，本安装器不会降级或替换它。
english.DowngradeBlocked=A newer version is installed. This installer will not downgrade it.
chinesesimplified.GuardFailure=无法确认启动器已正常退出，已停止安装。请从托盘退出对应实例后重试。
english.GuardFailure=Installation stopped because a normal launcher exit could not be confirmed. Exit its tray instances and retry.
chinesesimplified.GuardTimeout=等待退出超时，未开始替换程序文件。请正常退出启动器后重试。
english.GuardTimeout=Timed out before any application files were replaced. Exit the launcher normally and retry.
chinesesimplified.UninstallThroughHelper=请使用开始菜单中的“卸载 Nebula Launcher”或系统设置中的卸载入口。维护程序会先确认退出，并提供保留用户数据的选项。
english.UninstallThroughHelper=Use Uninstall Nebula Launcher in the Start menu or Windows Settings. The maintenance helper confirms exit and offers to preserve user data.
chinesesimplified.UninstallGuardFailure=无法确认维护程序及退出状态，卸载已停止，文件保持原状。
english.UninstallGuardFailure=The maintenance worker or exit state could not be confirmed. Uninstallation stopped before deleting files.

[Tasks]
Name: "desktopicon"; Description: "{cm:DesktopIcon}"; Flags: unchecked

[Files]
Source: "{#AppSource}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "{#MaintenanceSource}"; DestDir: "{app}"; DestName: "{#MaintenanceExe}"; Flags: ignoreversion
Source: "{#MaintenanceSource}"; DestDir: "{tmp}"; DestName: "{#MaintenanceExe}"; Flags: dontcopy

[INI]
Filename: "{app}\{#MarkerName}"; Section: "NebulaLauncher"; Key: "SchemaVersion"; String: "1"; Flags: uninsdeleteentry uninsdeletesectionifempty
Filename: "{app}\{#MarkerName}"; Section: "NebulaLauncher"; Key: "ProductId"; String: "{#ProductId}"; Flags: uninsdeleteentry uninsdeletesectionifempty
Filename: "{app}\{#MarkerName}"; Section: "NebulaLauncher"; Key: "Version"; String: "{#AppVersion}"; Flags: uninsdeleteentry uninsdeletesectionifempty
Filename: "{app}\{#MarkerName}"; Section: "NebulaLauncher"; Key: "NumericVersion"; String: "{#NumericVersion}"; Flags: uninsdeleteentry uninsdeletesectionifempty
Filename: "{app}\{#MarkerName}"; Section: "NebulaLauncher"; Key: "Uninstaller"; String: "{code:GetUninstallerName}"; Flags: uninsdeleteentry uninsdeletesectionifempty

[Icons]
Name: "{commonprograms}\Nebula Launcher\Nebula Launcher"; Filename: "{app}\{#LauncherExe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#LauncherExe}"
Name: "{commonprograms}\Nebula Launcher\{cm:UninstallEntry}"; Filename: "{app}\{#MaintenanceExe}"; Parameters: "--uninstall"; WorkingDir: "{app}"; IconFilename: "{app}\{#LauncherExe}"
Name: "{commondesktop}\Nebula Launcher"; Filename: "{app}\{#LauncherExe}"; WorkingDir: "{app}"; IconFilename: "{app}\{#LauncherExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#LauncherExe}"; WorkingDir: "{app}"; Description: "{cm:LaunchAfterSetup}"; Flags: nowait postinstall unchecked skipifsilent runasoriginaluser; Check: CanLaunchAsOriginalUser

[UninstallDelete]
Type: files; Name: "{app}\{#MarkerName}"

#include "RuntimePrerequisite.iss"

[Code]
#include "InstallerAppearance.iss"
const
  InstallationSection = 'NebulaLauncher';
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{{#ProductId}}_is1';
  GatePrefix = 'Global\NebulaLauncher-Maintenance-';
  ReparseAttribute = $400;
  InvalidAttributes = $FFFFFFFF;
  SynchronizeAccess = $100000;
  WaitObject = 0;
  WaitTimeout = 258;
  InvalidHandle = -1;
  PipePacketSize = 40;

type
  TGuardPacket = record
    Status, ProcessId: Cardinal;
    Nonce: array[0..31] of Byte;
  end;

var
  GuardNonce: String;
  GuardPipe: THandle;
  GuardProcess: THandle;
  OriginalUserLaunchAllowed: Boolean;

function GetFileAttributesW(lpFileName: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';
function GetCurrentProcessId: Cardinal;
  external 'GetCurrentProcessId@kernel32.dll stdcall';
function OpenProcess(dwDesiredAccess: Cardinal; bInheritHandle: Boolean; dwProcessId: Cardinal): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(hHandle: THandle; dwMilliseconds: Cardinal): Cardinal;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(hObject: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';
function GetLastError: Cardinal;
  external 'GetLastError@kernel32.dll stdcall';
function CreateFileW(lpFileName: String; dwDesiredAccess, dwShareMode: Cardinal; Security: THandle;
    dwCreationDisposition, dwFlagsAndAttributes: Cardinal; Template: THandle): THandle;
  external 'CreateFileW@kernel32.dll stdcall';
function PeekNamedPipe(Pipe: THandle; Buffer: THandle; BufferSize: Cardinal; BytesRead: THandle;
    var Available: Cardinal; BytesLeft: THandle): Boolean;
  external 'PeekNamedPipe@kernel32.dll stdcall';
function ReadFile(FileHandle: THandle; var Buffer: TGuardPacket; Size: Cardinal;
    var BytesRead: Cardinal; Overlapped: THandle): Boolean;
  external 'ReadFile@kernel32.dll stdcall';
function GetNamedPipeServerProcessId(Pipe: THandle; var ProcessId: Cardinal): Boolean;
  external 'GetNamedPipeServerProcessId@kernel32.dll stdcall';
function ConvertStringSecurityDescriptorToSecurityDescriptorW(Descriptor: String; Revision: Cardinal;
    var Security: THandle; var Size: Cardinal): Boolean;
  external 'ConvertStringSecurityDescriptorToSecurityDescriptorW@advapi32.dll stdcall';
function SetFileSecurityW(FileName: String; Information: Cardinal; Security: THandle): Boolean;
  external 'SetFileSecurityW@advapi32.dll stdcall';
function LocalFree(Memory: THandle): THandle;
  external 'LocalFree@kernel32.dll stdcall';

function PrepareOriginalUserHelper: Boolean;
var
  Security: THandle;
  Size: Cardinal;
begin
  Result := False;
  Security := 0;
  { Only the extracted executable becomes readable across UAC accounts. Setup's
    protected directory and executable write permissions remain unchanged. }
  if not ConvertStringSecurityDescriptorToSecurityDescriptorW(
      'D:P(A;;FA;;;SY)(A;;FA;;;BA)(A;;FRFX;;;BU)', 1, Security, Size) then Exit;
  try
    Result := SetFileSecurityW(ExpandConstant('{tmp}\{#MaintenanceExe}'), $80000004, Security);
  finally
    LocalFree(Security);
  end;
end;

function PacketHasNonce(const Packet: TGuardPacket): Boolean;
var I: Integer;
begin
  Result := Length(GuardNonce) = 32;
  if not Result then Exit;
  for I := 0 to 31 do
    if Packet.Nonce[I] <> Ord(GuardNonce[I + 1]) then begin
      Result := False;
      Exit;
    end;
end;

function CanonicalDirectory(const Directory: String): String;
begin
  Result := RemoveBackslashUnlessRoot(ExpandFileName(Directory));
end;

function IsHex(const Value: String; Count: Integer): Boolean;
var
  I: Integer;
begin
  Result := Length(Value) = Count;
  if not Result then Exit;
  for I := 1 to Count do
    if Pos(Uppercase(Value[I]), '0123456789ABCDEF') = 0 then begin
      Result := False;
      Exit;
    end;
end;

function HasReparseAncestor(const Path: String): Boolean;
var
  Current, Parent: String;
  Attributes, ErrorCode: Cardinal;
begin
  Result := True;
  Current := CanonicalDirectory(Path);
  while Current <> '' do begin
    Attributes := GetFileAttributesW(Current);
    if Attributes = InvalidAttributes then begin
      ErrorCode := GetLastError;
      if (ErrorCode <> 2) and (ErrorCode <> 3) then Exit;
    end;
    if (Attributes <> InvalidAttributes) and ((Attributes and ReparseAttribute) <> 0) then Exit;
    Parent := ExtractFileDir(Current);
    if CompareText(Current, Parent) = 0 then Break;
    Current := Parent;
  end;
  Result := False;
end;

function IsDirectoryNonempty(const Path: String): Boolean;
var
  Entry: TFindRec;
  ErrorCode: Cardinal;
begin
  Result := False;
  if FindFirst(AddBackslash(Path) + '*', Entry) then begin
    try
      repeat
        if (Entry.Name <> '.') and (Entry.Name <> '..') then begin
          Result := True;
          Break;
        end;
      until not FindNext(Entry);
    finally
      FindClose(Entry);
    end;
  end else begin
    ErrorCode := GetLastError;
    Result := (ErrorCode <> 2) and (ErrorCode <> 3);
  end;
end;

function ValidMarker(const Path: String): Boolean;
var
  Marker, Name: String;
begin
  Marker := AddBackslash(Path) + '{#MarkerName}';
  Name := GetIniString(InstallationSection, 'Uninstaller', '', Marker);
  Result := FileExists(Marker) and not HasReparseAncestor(Marker) and
    (GetIniString(InstallationSection, 'SchemaVersion', '', Marker) = '1') and
    (CompareText(GetIniString(InstallationSection, 'ProductId', '', Marker), '{#ProductId}') = 0) and
    (Pos('unins', Lowercase(Name)) = 1) and (CompareText(ExtractFileExt(Name), '.exe') = 0) and
    (Name = ExtractFileName(Name)) and FileExists(AddBackslash(Path) + Name);
end;

function ValidDirectorySpelling(const Path: String): Boolean;
var
  I: Integer;
  Segment, Spelling: String;
begin
  Result := False;
  if (Length(Path) < 4) or (Copy(Path, 2, 2) <> ':\') or (Pos(':', Copy(Path, 3, MaxInt)) <> 0) then Exit;
  Segment := '';
  Spelling := Path + '\';
  for I := 4 to Length(Spelling) do begin
    if Spelling[I] = '\' then begin
      if (Segment = '.') or (Segment = '..') then Exit;
      if Length(Segment) > 0 then
        if (Segment[Length(Segment)] = ' ') or (Segment[Length(Segment)] = '.') then Exit;
      Segment := '';
    end else Segment := Segment + Spelling[I];
  end;
  Result := True;
end;

function ValidateDestination: String;
var
  Path, WindowsPath, PreviousPath, Marker, PreviousVersion, RawPath: String;
  InstalledVersion, CandidateVersion: Int64;
begin
  Result := '';
  RawPath := ExpandConstant('{app}');
  Path := CanonicalDirectory(RawPath);
  WindowsPath := CanonicalDirectory(ExpandConstant('{win}'));
  if not ValidDirectorySpelling(RawPath) or
      (CompareText(Path, RemoveBackslashUnlessRoot(ExtractFileDrive(Path))) = 0) or
      (CompareText(Path, CanonicalDirectory(ExpandConstant('{pf64}'))) = 0) or
      (CompareText(Path, CanonicalDirectory(ExpandConstant('{pf32}'))) = 0) or
      (CompareText(Path, CanonicalDirectory(ExpandConstant('{commonappdata}'))) = 0) or
      (Pos(Uppercase(AddBackslash(CanonicalDirectory(ExpandConstant('{cf64}')))), Uppercase(AddBackslash(Path))) = 1) or
      (Pos(Uppercase(AddBackslash(CanonicalDirectory(ExpandConstant('{cf32}')))), Uppercase(AddBackslash(Path))) = 1) or
      (CompareText(Path, WindowsPath) = 0) or
      (Pos(Uppercase(AddBackslash(WindowsPath)), Uppercase(AddBackslash(Path))) = 1) or
      HasReparseAncestor(Path) or FileExists(Path) then begin
    Result := CustomMessage('InvalidDirectory');
    Exit;
  end;
  if RegQueryStringValue(HKLM64, UninstallKey, 'InstallLocation', PreviousPath) and
      (PreviousPath <> '') and (CompareText(CanonicalDirectory(PreviousPath), Path) <> 0) then begin
    Result := CustomMessage('FixedUpgradeDirectory');
    Exit;
  end;
  if IsDirectoryNonempty(Path) then begin
    if not ValidMarker(Path) then begin
      Result := CustomMessage('UnrecognizedDirectory');
      Exit;
    end;
    Marker := AddBackslash(Path) + '{#MarkerName}';
    PreviousVersion := GetIniString(InstallationSection, 'NumericVersion', '', Marker);
    if not StrToVersion(PreviousVersion, InstalledVersion) or
        not StrToVersion('{#NumericVersion}', CandidateVersion) then begin
      Result := CustomMessage('UnrecognizedDirectory');
      Exit;
    end;
    if ComparePackedVersion(InstalledVersion, CandidateVersion) > 0 then
      Result := CustomMessage('DowngradeBlocked');
  end;
end;

function GetUninstallerName(Param: String): String;
begin
  Result := ExtractFileName(ExpandConstant('{uninstallexe}'));
end;

function ReleaseInstallGuard: Boolean;
var
  I: Integer;
begin
  Result := True;
  if GuardPipe <> 0 then begin
    { Closing also releases a failed guard, and a killed installer closes its
      pipe automatically. No release file or writable elevated temp is needed. }
    CloseHandle(GuardPipe);
    GuardPipe := 0;
  end;
  if GuardProcess <> 0 then begin
    for I := 1 to 50 do begin
      if WaitForSingleObject(GuardProcess, 100) = WaitObject then Break;
    end;
    Result := WaitForSingleObject(GuardProcess, 0) = WaitObject;
  end;
  if Result then begin
    if GuardProcess <> 0 then CloseHandle(GuardProcess);
    GuardProcess := 0;
  end else begin
    OriginalUserLaunchAllowed := False;
    Log('Maintenance guard release was not confirmed; launch after installation is disabled.');
  end;
end;

function CanLaunchAsOriginalUser: Boolean;
begin
  Result := OriginalUserLaunchAllowed and (GuardPipe = 0) and (GuardProcess = 0) and not RuntimeRestartRequired;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Error: String;
begin
  Result := True;
  if CurPageID = wpSelectDir then begin
    Error := ValidateDestination;
    if Error <> '' then begin
      SuppressibleMsgBox(Error, mbError, MB_OK, IDOK);
      Result := False;
    end;
  end;
end;

#include "LegacyRuntimeMigration.iss"

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Parameters, PipeName, ProbeParameters: String;
  ResultCode, I: Integer;
  Available, ReadCount, WorkerPid: Cardinal;
  Packet: TGuardPacket;
  CandidatePipe: THandle;
begin
  OriginalUserLaunchAllowed := False;
  Result := ValidateDestination;
  if Result <> '' then Exit;
  if not ReleaseInstallGuard then begin
    Result := CustomMessage('GuardFailure');
    Exit;
  end;
  Result := EnsureDesktopRuntime(NeedsRestart);
  if Result <> '' then Exit;
  ExtractTemporaryFile('{#MaintenanceExe}');
  if not PrepareOriginalUserHelper then begin
    Result := CustomMessage('GuardFailure');
    Exit;
  end;
  GuardNonce := Copy(GetSHA256OfString(Utf8Encode(GetDateTimeString('yyyymmddhhnnsszzz', #0, #0) +
    IntToStr(GetCurrentProcessId) + IntToStr(Random($7FFFFFFF)) + IntToStr(Random($7FFFFFFF)))), 1, 32);
  PipeName := '\\.\pipe\NebulaLauncher-Install-' + GuardNonce;
  Parameters := '--guard-install --install-exe ' + AddQuotes(ExpandConstant('{app}\{#LauncherExe}')) +
    ' --parent-pid ' + IntToStr(GetCurrentProcessId) + ' --nonce ' + GuardNonce;
  try
    if not ExecAsOriginalUser(ExpandConstant('{tmp}\{#MaintenanceExe}'), Parameters, ExpandConstant('{tmp}'),
        SW_HIDE, ewNoWait, ResultCode) then begin
      Result := CustomMessage('GuardFailure');
      ReleaseInstallGuard;
      Exit;
    end;
  except
    Result := CustomMessage('GuardFailure');
    ReleaseInstallGuard;
    Exit;
  end;
  Result := CustomMessage('GuardTimeout');
  for I := 1 to 450 do begin
    if GuardPipe = 0 then begin
      { Request only data I/O and synchronization, never GENERIC_WRITE's
        FILE_CREATE_PIPE_INSTANCE bit or pipe DACL/owner permissions. }
      CandidatePipe := CreateFileW(PipeName, $00100003, 0, 0, 3, 0, 0);
      if CandidatePipe <> InvalidHandle then GuardPipe := CandidatePipe;
    end;
    if GuardPipe <> 0 then begin
      if not PeekNamedPipe(GuardPipe, 0, 0, 0, Available, 0) then begin
        Result := CustomMessage('GuardFailure');
        Break;
      end;
      if Available >= PipePacketSize then begin
        if ReadFile(GuardPipe, Packet, PipePacketSize, ReadCount, 0) and (ReadCount = PipePacketSize) and
            PacketHasNonce(Packet) and GetNamedPipeServerProcessId(GuardPipe, WorkerPid) and
            (WorkerPid > 0) and (Packet.ProcessId = WorkerPid) then begin
          if (Packet.Status = 1) or (Packet.Status = 2) then begin
            GuardProcess := OpenProcess(SynchronizeAccess, False, WorkerPid);
            if (GuardProcess <> 0) and (WaitForSingleObject(GuardProcess, 0) = WaitTimeout) then begin
              OriginalUserLaunchAllowed := Packet.Status = 1;
              Result := ValidateDestination;
              if Result = '' then begin
                ProbeParameters := '--check-empty --install-exe ' + AddQuotes(ExpandConstant('{app}\{#LauncherExe}')) +
                  ' --require-maintenance-gate';
                if Exec(ExpandConstant('{tmp}\{#MaintenanceExe}'), ProbeParameters, ExpandConstant('{tmp}'),
                    SW_HIDE, ewWaitUntilTerminated, ResultCode) and (ResultCode = 0) and
                    (WaitForSingleObject(GuardProcess, 0) = WaitTimeout) and
                    PeekNamedPipe(GuardPipe, 0, 0, 0, Available, 0) then begin
                  Result := BeginLegacyRuntimeMigration(ExpandConstant('{app}'));
                  if Result <> '' then ReleaseInstallGuard;
                  Exit;
                end;
                Result := CustomMessage('GuardFailure');
              end;
            end;
          end;
        end;
        Result := CustomMessage('GuardFailure');
        Break;
      end;
    end;
    Sleep(100);
  end;
  ReleaseInstallGuard;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssPostInstall then begin
    CommitLegacyRuntimeMigration;
    if not RegWriteStringValue(HKLM64, UninstallKey, 'UninstallString',
        AddQuotes(ExpandConstant('{app}\{#MaintenanceExe}')) + ' --uninstall') then
      RaiseException('Unable to register the maintenance uninstall entry.');
    RegDeleteValue(HKLM64, UninstallKey, 'QuietUninstallString');
    ReleaseInstallGuard;
  end;
end;

procedure DeinitializeSetup;
begin
  EndLegacyRuntimeMigration;
  ReleaseInstallGuard;
  if GuardProcess <> 0 then CloseHandle(GuardProcess);
end;

function InitializeUninstall: Boolean;
var
  Gate, Nonce, Worker, Parameters: String;
  WorkerPid, ResultCode: Integer;
  WorkerProcess: THandle;
begin
  Result := False;
  Gate := ExpandConstant('{param:MaintenanceGate|}');
  if not DesktopRuntimeInstalled then begin
    MsgBox(CustomMessage('RuntimeUninstallMissing'), mbError, MB_OK);
    Exit;
  end;
  Nonce := ExpandConstant('{param:MaintenanceNonce|}');
  Worker := ExpandConstant('{param:MaintenanceWorker|}');
  WorkerPid := StrToIntDef(Worker, 0);
  if (Copy(Gate, 1, Length(GatePrefix)) <> GatePrefix) or
      not IsHex(Copy(Gate, Length(GatePrefix) + 1, MaxInt), 64) or not IsHex(Nonce, 32) or (WorkerPid <= 0) then begin
    MsgBox(CustomMessage('UninstallThroughHelper'), mbError, MB_OK);
    Exit;
  end;
  if not ValidMarker(ExpandConstant('{app}')) or HasReparseAncestor(ExpandConstant('{app}')) then begin
    MsgBox(CustomMessage('UninstallGuardFailure'), mbError, MB_OK);
    Exit;
  end;
  WorkerProcess := OpenProcess(SynchronizeAccess, False, WorkerPid);
  if WorkerProcess = 0 then begin
    MsgBox(CustomMessage('UninstallGuardFailure'), mbError, MB_OK);
    Exit;
  end;
  try
    if WaitForSingleObject(WorkerProcess, 0) <> WaitTimeout then Exit;
    Parameters := '--check-empty --install-exe ' + AddQuotes(ExpandConstant('{app}\{#LauncherExe}')) +
      ' --require-maintenance-gate --expected-gate ' + AddQuotes(Gate);
    if not Exec(ExpandConstant('{app}\{#MaintenanceExe}'), Parameters, ExpandConstant('{app}'),
        SW_HIDE, ewWaitUntilTerminated, ResultCode) or (ResultCode <> 0) or
        (WaitForSingleObject(WorkerProcess, 0) <> WaitTimeout) then begin
      MsgBox(CustomMessage('UninstallGuardFailure'), mbError, MB_OK);
      Exit;
    end;
    Result := True;
  finally
    CloseHandle(WorkerProcess);
  end;
end;

procedure InitializeWizard;
begin
  InitializeInstallerAppearance;
  InitializeRuntimePrerequisite;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo,
    MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo;
  if MemoTasksInfo <> '' then Result := Result + NewLine + NewLine + MemoTasksInfo;
  Result := Result + NewLine + NewLine + RuntimeReadySummary;
end;

function NeedRestart: Boolean;
begin
  Result := RuntimeRestartRequired;
end;
