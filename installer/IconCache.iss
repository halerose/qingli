const
  SHGFI_SYSICONINDEX = $4000;

type
  TPurgeShellFileInfo = record
    Icon: THandle;
    IconIndex: Integer;
    Attributes: LongWord;
    DisplayName: array[0..259] of Word;
    TypeName: array[0..79] of Word;
  end;

function SHGetFileInfoW(FileName: String; FileAttributes: LongWord;
  var FileInfo: TPurgeShellFileInfo; FileInfoSize, Flags: LongWord): THandle;
  external 'SHGetFileInfoW@shell32.dll stdcall setuponly';
procedure SHUpdateImageW(FileName: String; IconIndex: Integer; Flags: LongWord;
  ImageListIndex: Integer);
  external 'SHUpdateImageW@shell32.dll stdcall setuponly';

procedure RefreshPurgeIcon(const FileName: String);
var
  FileInfo: TPurgeShellFileInfo;
begin
  // Explorer can keep the previous image when Setup replaces a file at the same path.
  try
    if SHGetFileInfoW(FileName, 0, FileInfo, SizeOf(FileInfo), SHGFI_SYSICONINDEX) <> 0 then
    begin
      SHUpdateImageW(FileName, 0, 0, FileInfo.IconIndex);
      Log('Requested Windows icon refresh for ' + ExtractFileName(FileName));
    end;
  except
    Log('Could not refresh the Purge icon: ' + GetExceptionMessage);
  end;
end;
