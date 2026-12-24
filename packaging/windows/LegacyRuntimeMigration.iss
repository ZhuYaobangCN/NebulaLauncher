{ Only exact, previously shipped runtime files can be moved. The caller must
  hold the normal maintenance guard and validate the existing installation. }
#ifndef LegacyRuntimeFixture
#include "LegacyRuntimeFiles.iss"
#endif

var
  LegacyRoot, LegacyStage: String;
  LegacyEntries: TStringList;
  LegacyCommitted: Boolean;

function LegacyEntryPath(const Entry: String): String;
begin
  Result := Copy(Entry, 1, Pos('|', Entry) - 1);
end;

function LegacySafeRelative(const Path: String): Boolean;
begin
  Result := (Path <> '') and (Path[1] <> '\') and (Pos(':', Path) = 0) and
    (Pos('/', Path) = 0) and (Pos('..', Path) = 0) and (Pos('\\', Path) = 0) and
    (Path[Length(Path)] <> '\');
end;

function LegacyHashMatches(const Path, Entry: String): Boolean;
var
  Hash: String;
begin
  Result := False;
  if not FileExists(Path) or HasReparseAncestor(Path) then Exit;
  Hash := Lowercase(GetSHA256OfFile(Path));
  Result := Pos('|' + Hash + '|', Lowercase(Entry) + '|') > 0;
end;

function LegacyEntryFor(const Relative: String): String;
var I: Integer;
begin
  Result := '';
  for I := 0 to LegacyEntries.Count - 1 do
    if CompareText(LegacyEntryPath(LegacyEntries[I]), Relative) = 0 then begin
      Result := LegacyEntries[I];
      Exit;
    end;
end;

function LegacyValidateStage(const Relative: String): Boolean;
var
  FindRec: TFindRec;
  Name, Path, Entry: String;
begin
  Result := False;
  Path := AddBackslash(LegacyStage) + Relative;
  if HasReparseAncestor(Path) then Exit;
  Result := True;
  if not FindFirst(AddBackslash(Path) + '*', FindRec) then Exit;
  try
    repeat
      if (FindRec.Name <> '.') and (FindRec.Name <> '..') then begin
        Name := Relative + FindRec.Name;
        Path := AddBackslash(LegacyStage) + Name;
        if HasReparseAncestor(Path) then begin Result := False; Exit; end;
        if (FindRec.Attributes and FILE_ATTRIBUTE_DIRECTORY) <> 0 then begin
          if not LegacyValidateStage(Name + '\') then begin Result := False; Exit; end;
        end else if CompareText(Name, 'receipt.ini') <> 0 then begin
          Entry := LegacyEntryFor(Name);
          if (Entry = '') or not LegacyHashMatches(Path, Entry) then begin Result := False; Exit; end;
        end;
      end;
    until not FindNext(FindRec);
  finally
    FindClose(FindRec);
  end;
end;

procedure LegacyRemoveEmptyParents(const FilePath: String);
var Path, Parent: String;
begin
  Path := ExtractFileDir(FilePath);
  while (Length(Path) > Length(LegacyStage)) and
      (CompareText(Copy(Path, 1, Length(LegacyStage) + 1), LegacyStage + '\') = 0) do begin
    if HasReparseAncestor(Path) or not RemoveDir(Path) then Exit;
    Parent := ExtractFileDir(Path);
    if Parent = Path then Exit;
    Path := Parent;
  end;
end;

function LegacyStageOwned: Boolean;
var Receipt: String;
begin
  Receipt := AddBackslash(LegacyStage) + 'receipt.ini';
  Result := FileExists(Receipt) and not HasReparseAncestor(Receipt) and
    (GetIniString('Migration', 'Schema', '', Receipt) = '1') and
    (GetIniString('Migration', 'Product', '', Receipt) = '{#ProductId}') and
    (CompareText(GetIniString('Migration', 'Root', '', Receipt), LegacyRoot) = 0) and
    LegacyValidateStage('');
end;

function LegacyWriteReceipt(const State: String): Boolean;
var Receipt: String;
begin
  Receipt := AddBackslash(LegacyStage) + 'receipt.ini';
  Result := not HasReparseAncestor(Receipt) and
    SetIniString('Migration', 'Schema', '1', Receipt) and
    SetIniString('Migration', 'Product', '{#ProductId}', Receipt) and
    SetIniString('Migration', 'Root', LegacyRoot, Receipt) and
    SetIniString('Migration', 'TargetConfigSha256', '{#AppRuntimeConfigSha256}', Receipt) and
    SetIniString('Migration', 'State', State, Receipt);
end;

function LegacyTargetPresent: Boolean;
var Path, Expected: String;
begin
  Path := LegacyRoot + '\NebulaLauncher.App.runtimeconfig.json';
  Expected := GetIniString('Migration', 'TargetConfigSha256', '', LegacyStage + '\receipt.ini');
  Result := False;
  if (Length(Expected) <> 64) or not FileExists(Path) or HasReparseAncestor(Path) then Exit;
  Result := CompareText(GetSHA256OfFile(Path), Expected) = 0;
end;

function LegacyFinishStage(Restore: Boolean): Boolean;
var I: Integer; Relative, Source, Destination: String;
begin
  Result := False;
  if not DirExists(LegacyStage) then begin Result := True; Exit; end;
  if not LegacyStageOwned then Exit;
  { Check every restoration destination before changing anything. Never replace
    an unexpected file, even if another process edited the installation. }
  if Restore then
    for I := 0 to LegacyEntries.Count - 1 do begin
      Relative := LegacyEntryPath(LegacyEntries[I]);
      Source := AddBackslash(LegacyStage) + Relative;
      Destination := AddBackslash(LegacyRoot) + Relative;
      if FileExists(Source) then begin
        if HasReparseAncestor(Destination) or DirExists(Destination) then Exit;
        if FileExists(Destination) and
            (CompareText(GetSHA256OfFile(Source), GetSHA256OfFile(Destination)) <> 0) then Exit;
      end;
    end;
  for I := 0 to LegacyEntries.Count - 1 do begin
    Relative := LegacyEntryPath(LegacyEntries[I]);
    Source := AddBackslash(LegacyStage) + Relative;
    Destination := AddBackslash(LegacyRoot) + Relative;
    if FileExists(Source) then begin
      if not LegacyHashMatches(Source, LegacyEntries[I]) then Exit;
      if Restore and not FileExists(Destination) then begin
        if HasReparseAncestor(Destination) or not ForceDirectories(ExtractFileDir(Destination)) or
            not RenameFile(Source, Destination) then Exit;
      end else begin
        if Restore and (CompareText(GetSHA256OfFile(Source), GetSHA256OfFile(Destination)) <> 0) then Exit;
        if not DeleteFile(Source) then Exit;
      end;
      LegacyRemoveEmptyParents(Source);
    end;
  end;
  if not DeleteFile(AddBackslash(LegacyStage) + 'receipt.ini') then Exit;
  Result := RemoveDir(LegacyStage);
end;

function LegacyMigrationError: String;
begin
  if ActiveLanguage = 'chinesesimplified' then
    Result := '无法安全整理旧版运行时文件，已停止安装并保留未知文件。请保留用户数据卸载旧版后重装；若安装目录包含 .nebula-runtime-migration，请保留该备份目录以便恢复。'
  else
    Result := 'Old runtime files could not be migrated safely. Unknown files were preserved. Uninstall the old version with user data preserved, then reinstall. Keep any .nebula-runtime-migration folder for recovery.';
end;

function BeginLegacyRuntimeMigration(const Root: String): String;
var I: Integer; Relative, Source, Destination, State: String; AnyFiles: Boolean;
begin
  Result := LegacyMigrationError;
  LegacyRoot := RemoveBackslashUnlessRoot(ExpandFileName(Root));
  LegacyStage := LegacyRoot + '\.nebula-runtime-migration';
  LegacyCommitted := False;
  if LegacyEntries = nil then begin
    LegacyEntries := TStringList.Create;
    AddLegacyRuntimeFiles(LegacyEntries);
  end;
  if HasReparseAncestor(LegacyRoot) or HasReparseAncestor(LegacyStage) or FileExists(LegacyStage) then Exit;
  if DirExists(LegacyStage) then begin
    if not LegacyStageOwned then Exit;
    State := GetIniString('Migration', 'State', '', LegacyStage + '\receipt.ini');
    if (State <> 'staged') and (State <> 'committed') then Exit;
    if not LegacyFinishStage((State = 'staged') and not LegacyTargetPresent) then Exit;
  end;
  AnyFiles := False;
  { Preflight the whole allowlist; unknown local hosts must not shadow shared .NET. }
  for I := 0 to LegacyEntries.Count - 1 do begin
    Relative := LegacyEntryPath(LegacyEntries[I]);
    if not LegacySafeRelative(Relative) then Exit;
    Source := AddBackslash(LegacyRoot) + Relative;
    if HasReparseAncestor(Source) then Exit;
    if (CompareText(Relative, 'hostfxr.dll') = 0) or
        (CompareText(Relative, 'hostpolicy.dll') = 0) or (CompareText(Relative, 'coreclr.dll') = 0) then
      if DirExists(Source) or (FileExists(Source) and not LegacyHashMatches(Source, LegacyEntries[I])) then Exit;
    if LegacyHashMatches(Source, LegacyEntries[I]) then AnyFiles := True;
  end;
  if not AnyFiles then begin Result := ''; Exit; end;
  if not CreateDir(LegacyStage) or not LegacyWriteReceipt('staged') then Exit;
  try
    for I := 0 to LegacyEntries.Count - 1 do begin
      Relative := LegacyEntryPath(LegacyEntries[I]);
      Source := AddBackslash(LegacyRoot) + Relative;
      Destination := AddBackslash(LegacyStage) + Relative;
      if LegacyHashMatches(Source, LegacyEntries[I]) then begin
        if HasReparseAncestor(Destination) or FileExists(Destination) or DirExists(Destination) or
            not ForceDirectories(ExtractFileDir(Destination)) or not RenameFile(Source, Destination) then Exit;
      end;
    end;
    Result := '';
  finally
    if Result <> '' then LegacyFinishStage(True);
  end;
end;

procedure CommitLegacyRuntimeMigration;
begin
  { Called only after application files and registration have succeeded. A
    cleanup failure must never put app-local hosts back into the new FDD app. }
  LegacyCommitted := True;
  if (LegacyEntries = nil) or not DirExists(LegacyStage) then Exit;
  if not LegacyStageOwned or not LegacyWriteReceipt('committed') or not LegacyFinishStage(False) then
    Log('Legacy runtime backup cleanup was incomplete; verified backup retained for the next maintenance attempt.');
end;

procedure EndLegacyRuntimeMigration;
begin
  if LegacyEntries = nil then Exit;
  if not LegacyCommitted and not LegacyFinishStage(not LegacyTargetPresent) then
    Log('Legacy runtime rollback could not complete; the migration backup was preserved.');
  LegacyEntries.Free;
  LegacyEntries := nil;
end;
