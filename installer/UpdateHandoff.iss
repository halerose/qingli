[Code]
function IsPurgeUpdate: Boolean;
begin
  Result := ExpandConstant('{param:PURGEUPDATE|0}') = '1';
end;

function OpenProcess(Access: LongWord; InheritHandle: Boolean; ProcessId: LongWord): THandle;
  external 'OpenProcess@kernel32.dll stdcall';
function WaitForSingleObject(Handle: THandle; Milliseconds: LongWord): LongWord;
  external 'WaitForSingleObject@kernel32.dll stdcall';
function CloseHandle(Handle: THandle): Boolean;
  external 'CloseHandle@kernel32.dll stdcall';

function InitializeSetup(): Boolean;
var
  ParentId, ErrorCode: Integer;
  Parent: THandle;
begin
  Result := True;
  if not IsPurgeUpdate then
    exit;

  // Wait before Inno checks AppMutex. The running app starts Setup and then
  // exits itself after the user selects the update; never terminate it here.
  ParentId := StrToIntDef(ExpandConstant('{param:PURGEPID|0}'), 0);
  Result := False;
  if ParentId > 0 then
  begin
    Parent := OpenProcess($00100000, False, ParentId); // SYNCHRONIZE only
    if Parent <> 0 then
    begin
      try
        Result := WaitForSingleObject(Parent, 30000) = 0; // WAIT_OBJECT_0
      finally
        CloseHandle(Parent);
      end;
    end
    else
    begin
      ErrorCode := DLLGetLastError;
      // ERROR_INVALID_PARAMETER means the process no longer exists. Access
      // denied and all other errors must stop installation, not bypass it.
      Result := ErrorCode = 87;
      if not Result then Log('Cannot wait for update process. Windows error ' + IntToStr(ErrorCode));
    end;
  end;
  if not Result then
    SuppressibleMsgBox(CustomMessage('UpdateWaitFailed'), mbError, MB_OK, IDOK);
end;
