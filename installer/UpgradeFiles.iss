const
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{#PurgeAppId}_is1';
  InventoryValue = 'PurgeInstalledFiles';
  // Released installers predating the inventory left this versioned .NET file behind.
  LegacyRuntimeFile = '3eb536b8bd054c0b4a19332d25ffc90787f307b0367bae4dc222417d8107d247' +
    '|mscordaccore_amd64_amd64_10.0.1526.53008.dll';

var
  InstallRoot: String;
  InstalledFiles, PreviousInventory: TStringList;

function GetFileAttributesW(FileName: String): LongWord;
  external 'GetFileAttributesW@kernel32.dll stdcall setuponly';

function IsRelativePayloadPath(const Path: String): Boolean;
var
  I: Integer;
  Segments: String;
begin
  Segments := '\' + Path + '\';
  Result := False;
  if (Pos('\\', Segments) > 0) or (Pos('.\', Segments) > 0) or
    (Pos(' \', Segments) > 0) then
    exit;
  for I := 1 to Length(Path) do
    if (Ord(Path[I]) < 32) or (Pos(Path[I], ':/*?"<>|') > 0) then
      exit;
  Result := True;
end;

function IsOrdinaryInstalledFile(const FileName: String): Boolean;
var
  Path, Parent: String;
  Attributes: LongWord;
begin
  Result := False;
  if not FileExists(FileName) then
    exit;
  Path := FileName;
  // Check the file and every ancestor, including a redirected installation root.
  while Path <> '' do
  begin
    Attributes := GetFileAttributesW(Path);
    Log('Inventory fixture attributes: ' + Path + ' => ' + IntToStr(Integer(Attributes)));
    if (Attributes = $FFFFFFFF) or ((Attributes and $400) <> 0) then
      exit;
    Parent := ExtractFileDir(Path);
    if Parent = Path then
      break;
    Path := Parent;
  end;
  Result := True;
end;

procedure RecordInstalledFile;
var
  Target, RelativePath: String;
begin
  Target := CurrentFilename;
  Log('Inventory fixture track: ' + Target + ' under ' + InstallRoot);
  if CompareText(Copy(Target, 1, Length(InstallRoot)), InstallRoot) <> 0 then
    exit;
  RelativePath := Copy(Target, Length(InstallRoot) + 1, Length(Target));
  if IsRelativePayloadPath(RelativePath) then
    InstalledFiles.Add(RelativePath);
end;

procedure LoadPreviousInventory;
var
  RegisteredLocation, Inventory: String;
begin
  if not RegQueryStringValue(HKEY_AUTO, UninstallKey, 'InstallLocation', RegisteredLocation) then
  begin
    Log('Inventory fixture could not read install location: ' + UninstallKey);
    exit;
  end;
  Log('Inventory fixture found install location: ' + RegisteredLocation);
  if CompareText(AddBackslash(RegisteredLocation), InstallRoot) <> 0 then
    exit;

  if RegQueryStringValue(HKEY_AUTO, UninstallKey, InventoryValue, Inventory) then
  begin
    PreviousInventory.Text := Inventory;
    if (PreviousInventory.Count > 0) and
      (CompareText(PreviousInventory[0], InstallRoot) = 0) then
    begin
      PreviousInventory.Delete(0);
      exit;
    end;
    PreviousInventory.Clear;
  end;
  PreviousInventory.Add(LegacyRuntimeFile);
end;

procedure RemoveObsoleteFile(const Entry: String; NewInventory: TStringList);
var
  Digest, RelativePath, FileName: String;
begin
  // Inventory entries are SHA-256, a delimiter, then the relative payload path.
  if Pos('|', Entry) <> 65 then
    exit;
  Digest := Copy(Entry, 1, 64);
  RelativePath := Copy(Entry, 66, Length(Entry));
  if not IsRelativePayloadPath(RelativePath) or (InstalledFiles.IndexOf(RelativePath) >= 0) then
    exit;

  FileName := InstallRoot + RelativePath;
  if not IsOrdinaryInstalledFile(FileName) then
    exit;
  try
    if CompareText(GetSHA256OfFile(FileName), Digest) <> 0 then
      exit;
    if not IsOrdinaryInstalledFile(FileName) then
      exit;
    if DeleteFile(FileName) then
    begin
      Log('Removed obsolete Purge component: ' + RelativePath);
      exit;
    end;
  except
    Log(GetExceptionMessage);
  end;
  // Keep a locked or unreadable file eligible for a later installation.
  NewInventory.Add(Entry);
  Log('Will retry obsolete Purge component: ' + RelativePath);
end;

procedure UpdateInstalledFiles;
var
  I: Integer;
  FileName: String;
  NewInventory: TStringList;
begin
  if InstalledFiles.Count = 0 then
    exit;
  Log('Inventory fixture tracked ' + IntToStr(InstalledFiles.Count) + ' current files and ' + IntToStr(PreviousInventory.Count) + ' prior entries');
  NewInventory := TStringList.Create;
  try
    try
      NewInventory.Add(InstallRoot);
      for I := 0 to InstalledFiles.Count - 1 do
      begin
        FileName := InstallRoot + InstalledFiles[I];
        if IsOrdinaryInstalledFile(FileName) then
          NewInventory.Add(GetSHA256OfFile(FileName) + '|' + InstalledFiles[I]);
      end;
      for I := 0 to PreviousInventory.Count - 1 do
        RemoveObsoleteFile(PreviousInventory[I], NewInventory);
      if not RegWriteStringValue(HKEY_AUTO, UninstallKey, InventoryValue, NewInventory.Text) then
        Log('Could not save the Purge installed-file inventory.');
    except
      Log('Purge installed-file inventory update failed: ' + GetExceptionMessage);
    end;
  finally
    NewInventory.Free;
  end;
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep = ssInstall then
  begin
    InstallRoot := AddBackslash(ExpandFileName(ExpandConstant('{app}')));
    InstalledFiles := TStringList.Create;
    InstalledFiles.Sorted := True;
    PreviousInventory := TStringList.Create;
    LoadPreviousInventory;
  end
  else if CurStep = ssPostInstall then
    UpdateInstalledFiles;
end;

procedure DeinitializeSetup;
begin
  if InstalledFiles <> nil then
    InstalledFiles.Free;
  if PreviousInventory <> nil then
    PreviousInventory.Free;
end;
