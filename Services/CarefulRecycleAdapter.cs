using System.Runtime.InteropServices;

namespace PurgeWin.Services;

public enum CarefulRecycleError
{
    None,
    InvalidPath,
    ProtectedLocation,
    NotFound,
    ReparsePoint,
    PreDeleteRecycleFlagMissing,
    PostDeleteFailed,
    RecycleTargetMissing,
    RecycleTargetNotInRecycleBin,
    OperationFailed,
    OperationAborted,
    NoDeleteObserved,
    ComFailure,
}

public sealed record CarefulRecycleResult(
    bool Recycled,
    bool VerifiedInRecycleBin,
    CarefulRecycleError Error,
    int HResult,
    string Detail)
{
    public bool Success => Recycled && VerifiedInRecycleBin && Error == CarefulRecycleError.None;

    internal static CarefulRecycleResult Fail(CarefulRecycleError error, int hresult, string detail) =>
        new(false, false, error, hresult, detail);
}

/// Careful-mode recycle adapter. It only ever asks the shell to recycle one
/// item through IFileOperation with FOFX_RECYCLEONDELETE and FOF_ALLOWUNDO,
/// verifies the recycle semantics in PreDeleteItem/PostDeleteItem, and fails
/// closed on any missing flag, failed HRESULT, abort or unverified target.
/// It has no fallback to direct deletion and never empties the Recycle Bin.
public static class CarefulRecycleAdapter
{
    internal const uint TSF_DELETE_RECYCLE_IF_POSSIBLE = 0x00000080;
    internal const uint FOF_SILENT = 0x0004;
    internal const uint FOF_NOCONFIRMATION = 0x0010;
    internal const uint FOF_ALLOWUNDO = 0x0040;
    internal const uint FOF_NOCONFIRMMKDIR = 0x0200;
    internal const uint FOF_NOERRORUI = 0x0400;
    internal const uint FOFX_RECYCLEONDELETE = 0x00080000;
    internal const uint SafeOperationFlags =
        FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI | FOF_NOCONFIRMMKDIR | FOFX_RECYCLEONDELETE;

    private const uint COINIT_APARTMENTTHREADED = 0x2;
    private const uint CLSCTX_INPROC_SERVER = 0x1;
    private const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;
    private const int E_ABORT = unchecked((int)0x80004004);
    private const int E_FAIL = unchecked((int)0x80004005);
    private const int E_INVALIDARG = unchecked((int)0x80070057);
    private const int E_ACCESSDENIED = unchecked((int)0x80070005);
    private const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    private const int HRESULT_FILE_NOT_FOUND = unchecked((int)0x80070002);

    private static readonly Guid FileOperationClsid = new("3AD05575-8857-4850-9277-11B85BDB8E09");

    public static bool ValidatePreDeleteFlags(uint dwFlags) =>
        (dwFlags & TSF_DELETE_RECYCLE_IF_POSSIBLE) != 0;

    public static CarefulRecycleResult Recycle(string? path)
    {
        var normalized = PathScope.Normalize(path);
        if (normalized is null || normalized.Length < 4 || normalized.StartsWith(@"\\", StringComparison.Ordinal) ||
            normalized.IndexOf(':', 2) >= 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.InvalidPath, E_INVALIDARG, "path is not a valid fully qualified drive path");
        if (DeletionSafetyPolicy.IsProtected(normalized) || DeletionSafetyPolicy.IsSystemPath(normalized))
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.ProtectedLocation, E_ACCESSDENIED, "protected location cannot be recycled");
        if (!File.Exists(normalized) && !Directory.Exists(normalized))
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.NotFound, HRESULT_FILE_NOT_FOUND, "path does not exist");

        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(normalized);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return CarefulRecycleResult.Fail(CarefulRecycleError.NotFound, e.HResult, e.Message);
        }
        if ((attributes & FileAttributes.ReparsePoint) != 0)
            return CarefulRecycleResult.Fail(
                CarefulRecycleError.ReparsePoint, E_FAIL, "reparse points are not recycled by this adapter");

        try
        {
            return RunOnSta(() => RecycleOnSta(normalized));
        }
        catch (Exception e)
        {
            return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, e.HResult, e.Message);
        }
    }

    internal static bool ProbeCom(out int hresult)
    {
        var result = E_FAIL;
        try
        {
            result = RunOnSta(() =>
            {
                var initHr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
                var initialized = initHr >= 0;
                try
                {
                    if (initHr < 0 && initHr != RPC_E_CHANGED_MODE) return initHr;
                    var clsid = FileOperationClsid;
                    var iid = typeof(IFileOperation).GUID;
                    var hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out var operation);
                    if (hr < 0 || operation is null) return hr;
                    try
                    {
                        hr = operation.SetOperationFlags(SafeOperationFlags);
                        if (hr < 0) return hr;
                        var sink = new RecycleProgressSink("");
                        hr = operation.Advise(sink, out var cookie);
                        if (hr < 0) return hr;
                        return operation.Unadvise(cookie);
                    }
                    finally
                    {
                        ReleaseCom(operation);
                    }
                }
                finally
                {
                    if (initialized) CoUninitialize();
                }
            });
        }
        catch (Exception e)
        {
            result = e.HResult;
        }
        hresult = result;
        return result >= 0;
    }

    private static CarefulRecycleResult RecycleOnSta(string normalizedPath)
    {
        var initHr = CoInitializeEx(IntPtr.Zero, COINIT_APARTMENTTHREADED);
        var initialized = initHr >= 0;
        try
        {
            if (initHr < 0 && initHr != RPC_E_CHANGED_MODE)
                return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, initHr, "CoInitializeEx failed");

            var clsid = FileOperationClsid;
            var iid = typeof(IFileOperation).GUID;
            var hr = CoCreateInstance(ref clsid, IntPtr.Zero, CLSCTX_INPROC_SERVER, ref iid, out var operation);
            if (hr < 0 || operation is null)
                return CarefulRecycleResult.Fail(
                    CarefulRecycleError.ComFailure, hr, "CoCreateInstance(FileOperation) failed");

            IShellItem? item = null;
            uint cookie = 0;
            var advised = false;
            try
            {
                hr = operation.SetOperationFlags(SafeOperationFlags);
                if (hr < 0)
                    return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, hr, "SetOperationFlags failed");

                var sink = new RecycleProgressSink(normalizedPath);
                hr = operation.Advise(sink, out cookie);
                if (hr < 0)
                    return CarefulRecycleResult.Fail(CarefulRecycleError.ComFailure, hr, "Advise failed");
                advised = true;

                var itemIid = typeof(IShellItem).GUID;
                hr = SHCreateItemFromParsingName(normalizedPath, IntPtr.Zero, ref itemIid, out item);
                if (hr < 0 || item is null)
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.ComFailure, hr, "SHCreateItemFromParsingName failed");

                hr = operation.DeleteItem(item, null);
                if (hr < 0)
                    return CarefulRecycleResult.Fail(CarefulRecycleError.OperationFailed, hr, "DeleteItem failed");

                var performHr = operation.PerformOperations();
                var abortedHr = operation.GetAnyOperationsAborted(out var aborted);

                if (sink.PreDeleteRejected)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.PreDeleteRecycleFlagMissing, sink.PreDeleteHResult, sink.Detail);
                }
                if (sink.PostDeleteError != CarefulRecycleError.None)
                {
                    return CarefulRecycleResult.Fail(
                        sink.PostDeleteError, sink.PostDeleteHResult, sink.Detail);
                }
                if (performHr < 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.OperationFailed, performHr,
                        $"PerformOperations failed (HRESULT 0x{performHr:X8})");
                }
                if (sink.FinishHResult < 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.OperationFailed, sink.FinishHResult,
                        $"FinishOperations reported failure (HRESULT 0x{sink.FinishHResult:X8})");
                }
                if (abortedHr < 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.ComFailure, abortedHr, "GetAnyOperationsAborted failed");
                }
                if (aborted != 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.OperationAborted, E_ABORT, "The shell operation was aborted");
                }
                if (!sink.PostDeleteObserved)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.NoDeleteObserved, E_FAIL, "PostDeleteItem was not observed");
                }
                if (sink.PostDeleteHResult < 0)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.PostDeleteFailed, sink.PostDeleteHResult,
                        $"PostDeleteItem reported failure (HRESULT 0x{sink.PostDeleteHResult:X8})");
                }
                if (!sink.RecycleTargetVerified)
                {
                    return CarefulRecycleResult.Fail(
                        CarefulRecycleError.RecycleTargetNotInRecycleBin, E_FAIL,
                        sink.Detail.Length > 0
                            ? sink.Detail
                            : "The recycled item could not be verified in the Recycle Bin");
                }
                return new CarefulRecycleResult(true, true, CarefulRecycleError.None, 0, "");
            }
            finally
            {
                if (advised) operation.Unadvise(cookie);
                ReleaseCom(item);
                ReleaseCom(operation);
            }
        }
        finally
        {
            if (initialized) CoUninitialize();
        }
    }

    private static T RunOnSta<T>(Func<T> action)
    {
        T result = default!;
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception e)
            {
                failure = e;
            }
        })
        {
            IsBackground = true,
            Name = "Purge-CarefulRecycle",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw new InvalidOperationException("Careful recycle thread failed.", failure);
        return result;
    }

    private static void ReleaseCom(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.FinalReleaseComObject(value);
    }

    private static string? TryGetShellItemPath(IntPtr shellItemPointer)
    {
        object? wrapper = null;
        try
        {
            wrapper = Marshal.GetObjectForIUnknown(shellItemPointer);
            if (wrapper is not IShellItem item) return null;
            var hr = item.GetDisplayName(SIGDN_DESKTOPABSOLUTEPARSING, out var namePointer);
            if (hr < 0 || namePointer == IntPtr.Zero) return null;
            try
            {
                return Marshal.PtrToStringUni(namePointer);
            }
            finally
            {
                Marshal.FreeCoTaskMem(namePointer);
            }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException)
        {
            return null;
        }
        finally
        {
            if (wrapper is not null && Marshal.IsComObject(wrapper)) Marshal.ReleaseComObject(wrapper);
        }
    }

    private static bool IsRecycleBinPath(string path)
    {
        var normalized = PathScope.Normalize(path);
        if (normalized is null) return false;
        var parts = normalized.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.Equals("$Recycle.Bin", StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class RecycleProgressSink : IFileOperationProgressSink
    {
        private readonly string _originalPath;

        public RecycleProgressSink(string originalPath)
        {
            _originalPath = originalPath;
        }

        public bool PreDeleteRejected { get; private set; }
        public int PreDeleteHResult { get; private set; }
        public bool PostDeleteObserved { get; private set; }
        public int PostDeleteHResult { get; private set; }
        public bool RecycleTargetVerified { get; private set; }
        public CarefulRecycleError PostDeleteError { get; private set; }
        public int FinishHResult { get; private set; }
        public string Detail { get; private set; } = "";

        public int StartOperations() => 0;

        public int FinishOperations(int hrResult)
        {
            FinishHResult = hrResult;
            return 0;
        }

        public int PreRenameItem(uint dwFlags, IntPtr psiItem, IntPtr pszNewName) => 0;

        public int PostRenameItem(
            uint dwFlags, IntPtr psiItem, IntPtr pszNewName, int hrRename, IntPtr psiNewlyCreated) => 0;

        public int PreMoveItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName) => 0;

        public int PostMoveItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName,
            int hrMove, IntPtr psiNewlyCreated) => 0;

        public int PreCopyItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName) => 0;

        public int PostCopyItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName,
            int hrCopy, IntPtr psiNewlyCreated) => 0;

        public int PreDeleteItem(uint dwFlags, IntPtr psiItem)
        {
            if (!ValidatePreDeleteFlags(dwFlags))
            {
                PreDeleteRejected = true;
                PreDeleteHResult = E_ABORT;
                Detail = $"PreDeleteItem flags 0x{dwFlags:X8} lack TSF_DELETE_RECYCLE_IF_POSSIBLE; recycle aborted.";
                return E_ABORT;
            }
            return 0;
        }

        public int PostDeleteItem(uint dwFlags, IntPtr psiItem, int hrDelete, IntPtr psiNewlyCreated)
        {
            PostDeleteObserved = true;
            PostDeleteHResult = hrDelete;
            if (hrDelete < 0)
            {
                PostDeleteError = CarefulRecycleError.PostDeleteFailed;
                Detail = $"PostDeleteItem reported HRESULT 0x{hrDelete:X8}.";
                return 0;
            }
            if (psiNewlyCreated == IntPtr.Zero)
            {
                PostDeleteError = CarefulRecycleError.RecycleTargetMissing;
                Detail = "PostDeleteItem did not provide a recycled target item.";
                return 0;
            }
            var recycledPath = TryGetShellItemPath(psiNewlyCreated);
            if (string.IsNullOrEmpty(recycledPath) || !IsRecycleBinPath(recycledPath) ||
                string.Equals(recycledPath, _originalPath, StringComparison.OrdinalIgnoreCase))
            {
                PostDeleteError = CarefulRecycleError.RecycleTargetNotInRecycleBin;
                Detail = $"Recycled target '{recycledPath}' is not inside the Recycle Bin.";
                return 0;
            }
            RecycleTargetVerified = true;
            return 0;
        }

        public int PreNewItem(uint dwFlags, IntPtr psiDestinationFolder, IntPtr pszNewName) => 0;

        public int PostNewItem(
            uint dwFlags, IntPtr psiDestinationFolder, IntPtr pszNewName, IntPtr pszTemplateName,
            uint dwFileAttributes, int hrNew, IntPtr psiNewItem) => 0;

        public int UpdateProgress(uint iWorkTotal, uint iWorkSoFar) => 0;

        public int ResetTimer() => 0;

        public int PauseTimer() => 0;

        public int ResumeTimer() => 0;
    }

    [ComImport]
    [Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IFileOperation
    {
        [PreserveSig] int Advise(
            [MarshalAs(UnmanagedType.Interface)] IFileOperationProgressSink pfops, out uint pdwCookie);
        [PreserveSig] int Unadvise(uint dwCookie);
        [PreserveSig] int SetOperationFlags(uint dwOperationFlags);
        [PreserveSig] int SetProgressMessage(IntPtr pszMessage);
        [PreserveSig] int SetProgressDialog(IntPtr popd);
        [PreserveSig] int SetProperties(IntPtr pproparray);
        [PreserveSig] int SetOwnerWindow(IntPtr hwndOwner);
        [PreserveSig] int ApplyPropertiesToItem(IntPtr psiItem);
        [PreserveSig] int ApplyPropertiesToItems(IntPtr punkItems);
        [PreserveSig] int RenameItem(IntPtr psiItem, IntPtr pszNewName, IntPtr pfopsItem);
        [PreserveSig] int RenameItems(IntPtr pUnkItems, IntPtr pszNewName);
        [PreserveSig] int MoveItem(
            IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName, IntPtr pfopsItem);
        [PreserveSig] int MoveItems(IntPtr punkItems, IntPtr psiDestinationFolder);
        [PreserveSig] int CopyItem(
            IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszCopyName, IntPtr pfopsItem);
        [PreserveSig] int CopyItems(IntPtr punkItems, IntPtr psiDestinationFolder);
        [PreserveSig] int DeleteItem(
            [MarshalAs(UnmanagedType.Interface)] IShellItem psiItem,
            [MarshalAs(UnmanagedType.Interface)] IFileOperationProgressSink? pfopsItem);
        [PreserveSig] int DeleteItems(IntPtr punkItems);
        [PreserveSig] int NewItem(
            IntPtr psiDestinationFolder, uint dwFileAttributes, IntPtr pszName,
            IntPtr pszTemplateName, IntPtr pfopsItem);
        [PreserveSig] int PerformOperations();
        [PreserveSig] int GetAnyOperationsAborted(out int pfAnyOperationsAborted);
    }

    [ComImport]
    [Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IFileOperationProgressSink
    {
        [PreserveSig] int StartOperations();
        [PreserveSig] int FinishOperations(int hrResult);
        [PreserveSig] int PreRenameItem(uint dwFlags, IntPtr psiItem, IntPtr pszNewName);
        [PreserveSig] int PostRenameItem(
            uint dwFlags, IntPtr psiItem, IntPtr pszNewName, int hrRename, IntPtr psiNewlyCreated);
        [PreserveSig] int PreMoveItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName);
        [PreserveSig] int PostMoveItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName,
            int hrMove, IntPtr psiNewlyCreated);
        [PreserveSig] int PreCopyItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName);
        [PreserveSig] int PostCopyItem(
            uint dwFlags, IntPtr psiItem, IntPtr psiDestinationFolder, IntPtr pszNewName,
            int hrCopy, IntPtr psiNewlyCreated);
        [PreserveSig] int PreDeleteItem(uint dwFlags, IntPtr psiItem);
        [PreserveSig] int PostDeleteItem(uint dwFlags, IntPtr psiItem, int hrDelete, IntPtr psiNewlyCreated);
        [PreserveSig] int PreNewItem(uint dwFlags, IntPtr psiDestinationFolder, IntPtr pszNewName);
        [PreserveSig] int PostNewItem(
            uint dwFlags, IntPtr psiDestinationFolder, IntPtr pszNewName, IntPtr pszTemplateName,
            uint dwFileAttributes, int hrNew, IntPtr psiNewItem);
        [PreserveSig] int UpdateProgress(uint iWorkTotal, uint iWorkSoFar);
        [PreserveSig] int ResetTimer();
        [PreserveSig] int PauseTimer();
        [PreserveSig] int ResumeTimer();
    }

    [ComImport]
    [Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IShellItem
    {
        [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int GetParent(out IShellItem ppsi);
        [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
        [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
        [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
    }

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [DllImport("ole32.dll")]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", PreserveSig = true)]
    private static extern int CoCreateInstance(
        ref Guid rclsid, IntPtr pUnkOuter, uint dwClsContext, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IFileOperation? ppv);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = true)]
    private static extern int SHCreateItemFromParsingName(
        string pszPath, IntPtr pbc, ref Guid riid,
        [MarshalAs(UnmanagedType.Interface)] out IShellItem? ppv);
}
