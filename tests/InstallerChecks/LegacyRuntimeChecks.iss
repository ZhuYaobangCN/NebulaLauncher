#define LegacyRuntimeFixture
#define ProductId "Nebula-Migration-Fixture"
#define AppRuntimeConfigSha256 "4e4f44554d4d590000000000000000000000000000000000000000000000000000"

[Setup]
AppName=Nebula runtime migration checks
AppVersion=1.0
CreateAppDir=no
Uninstallable=no
PrivilegesRequired=lowest
OutputDir={#FixtureOutput}
OutputBaseFilename=legacy-runtime-checks

[Code]
var
  Assertions: Integer;
  Report, FixtureRoot: String;

function MigrationAttributes(Path: String): Cardinal;
  external 'GetFileAttributesW@kernel32.dll stdcall';

function HasReparseAncestor(const Path: String): Boolean;
var Current, Parent: String; Attributes: Cardinal;
begin
  Current := ExpandFileName(Path);
  Result := True;
  while Current <> '' do begin
    Attributes := MigrationAttributes(Current);
    if (Attributes <> $FFFFFFFF) and ((Attributes and $400) <> 0) then Exit;
    Parent := ExtractFileDir(Current);
    if CompareText(Current, Parent) = 0 then Break;
    Current := Parent;
  end;
  Result := False;
end;

procedure AddLegacyRuntimeFiles(Entries: TStringList);
var Hash: String;
begin
  Hash := GetSHA256OfString('known runtime');
  Entries.Add('coreclr.dll|' + Hash);
  Entries.Add('System.Runtime.dll|' + Hash);
  Entries.Add('zh-CN\Desktop.resources.dll|' + Hash);
end;

#include "..\..\packaging\windows\LegacyRuntimeMigration.iss"

procedure Check(Condition: Boolean; const Name: String);
begin
  if not Condition then RaiseException('FAIL: ' + Name);
  Assertions := Assertions + 1;
  Report := Report + 'PASS: ' + Name + #13#10;
end;

procedure Put(const Path, Contents: String);
begin
  if not ForceDirectories(ExtractFileDir(Path)) or not SaveStringToFile(Path, Contents, False) then
    RaiseException('Unable to write isolated fixture');
end;

function CaseRoot(const Name: String): String;
begin
  Result := FixtureRoot + '\' + Name;
  Check(not DirExists(Result), 'fresh fixture ' + Name);
  ForceDirectories(Result);
end;

procedure SimulateProcessExit;
begin
  LegacyEntries.Free;
  LegacyEntries := nil;
end;

procedure CheckMigration;
var Root, Error: String;
begin
  Check(LegacySafeRelative('zh-CN\Desktop.resources.dll') and
    not LegacySafeRelative('..\foreign') and not LegacySafeRelative('C:\foreign') and
    not LegacySafeRelative('\foreign') and not LegacySafeRelative('a/b'), 'bounded relative paths');
  Root := CaseRoot('empty');
  Check(BeginLegacyRuntimeMigration(Root) = '', 'new install requires no migration');
  EndLegacyRuntimeMigration;
  Check(not DirExists(Root + '\.nebula-runtime-migration'), 'no backup for empty install');

  Root := CaseRoot('commit');
  Put(Root + '\coreclr.dll', 'known runtime');
  Put(Root + '\zh-CN\Desktop.resources.dll', 'known runtime');
  Put(Root + '\user.txt', 'keep');
  Check(BeginLegacyRuntimeMigration(Root) = '', 'known files stage');
  Check(not FileExists(Root + '\coreclr.dll') and FileExists(Root + '\.nebula-runtime-migration\coreclr.dll'), 'move only known runtime');
  CommitLegacyRuntimeMigration;
  EndLegacyRuntimeMigration;
  Check(not DirExists(Root + '\.nebula-runtime-migration') and FileExists(Root + '\user.txt'), 'commit cleans owned backup and preserves additions');

  Root := CaseRoot('rollback');
  Put(Root + '\coreclr.dll', 'known runtime');
  Put(Root + '\zh-CN\Desktop.resources.dll', 'known runtime');
  Check(BeginLegacyRuntimeMigration(Root) = '', 'stage for rollback');
  EndLegacyRuntimeMigration;
  Check(FileExists(Root + '\coreclr.dll') and FileExists(Root + '\zh-CN\Desktop.resources.dll') and
    not DirExists(Root + '\.nebula-runtime-migration'), 'cancel restores original files');

  Root := CaseRoot('unknown-host');
  Put(Root + '\coreclr.dll', 'foreign');
  Put(Root + '\System.Runtime.dll', 'known runtime');
  Check(BeginLegacyRuntimeMigration(Root) <> '', 'unknown host blocks migration');
  EndLegacyRuntimeMigration;
  Check(FileExists(Root + '\System.Runtime.dll') and not DirExists(Root + '\.nebula-runtime-migration'), 'preflight failure moves nothing');

  Root := CaseRoot('modified-library');
  Put(Root + '\coreclr.dll', 'known runtime');
  Put(Root + '\System.Runtime.dll', 'user modified');
  Check(BeginLegacyRuntimeMigration(Root) = '', 'modified non-host is preserved');
  CommitLegacyRuntimeMigration;
  EndLegacyRuntimeMigration;
  Check(GetSHA256OfFile(Root + '\System.Runtime.dll') = GetSHA256OfString('user modified'), 'modified file not deleted');

  Root := CaseRoot('foreign-backup');
  Put(Root + '\.nebula-runtime-migration\user.txt', 'foreign');
  Check(BeginLegacyRuntimeMigration(Root) <> '', 'foreign backup rejected');
  EndLegacyRuntimeMigration;
  Check(FileExists(Root + '\.nebula-runtime-migration\user.txt'), 'foreign backup preserved');

  Root := CaseRoot('interrupted-before-copy');
  Put(Root + '\coreclr.dll', 'known runtime');
  Check(BeginLegacyRuntimeMigration(Root) = '', 'stage before simulated interruption');
  SimulateProcessExit;
  Check(BeginLegacyRuntimeMigration(Root) = '', 'recover staged receipt and retry');
  EndLegacyRuntimeMigration;
  Check(FileExists(Root + '\coreclr.dll'), 'recovered install can still roll back');

  Root := CaseRoot('interrupted-after-copy');
  Put(Root + '\coreclr.dll', 'known runtime');
  Check(BeginLegacyRuntimeMigration(Root) = '', 'stage before simulated new app copy');
  Put(Root + '\NebulaLauncher.App.runtimeconfig.json', 'new configuration');
  SetIniString('Migration', 'TargetConfigSha256', GetSHA256OfString('new configuration'), LegacyStage + '\receipt.ini');
  SimulateProcessExit;
  Check(BeginLegacyRuntimeMigration(Root) = '', 'recover copied FDD configuration');
  EndLegacyRuntimeMigration;
  Check(not FileExists(Root + '\coreclr.dll') and not DirExists(Root + '\.nebula-runtime-migration'), 'never restore old host over newly copied FDD app');

  Root := CaseRoot('rollback-conflict');
  Put(Root + '\coreclr.dll', 'known runtime');
  Check(BeginLegacyRuntimeMigration(Root) = '', 'stage before destination conflict');
  Put(Root + '\coreclr.dll', 'changed by user');
  EndLegacyRuntimeMigration;
  Check((GetSHA256OfFile(Root + '\coreclr.dll') = GetSHA256OfString('changed by user')) and
    FileExists(Root + '\.nebula-runtime-migration\coreclr.dll'), 'rollback conflict preserves both files');
end;

function InitializeSetup: Boolean;
begin
  Result := False;
  FixtureRoot := ExpandConstant('{param:FixtureRoot}');
  try
    CheckMigration;
    Report := Report + 'PASS: ' + IntToStr(Assertions) + ' migration assertions; isolated files only.' + #13#10;
  except
    Report := Report + GetExceptionMessage + #13#10;
  end;
  SaveStringToFile(ExpandConstant('{param:Report}'), Report, False);
end;
