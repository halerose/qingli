using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

public static partial class RecycleBin
{
    private const uint PinReadAttributes = 0x0080;
    private const uint PinTraverse = 0x0020;
    private const uint PinShareReadWrite = 0x00000001 | 0x00000002;
    private const uint PinOpenExisting = 3;
    private const uint PinBackupSemantics = 0x02000000;
    private const uint PinOpenReparsePoint = 0x00200000;
    private const uint PinAttributeDirectory = 0x00000010;
    private const uint PinAttributeReparsePoint = 0x00000400;
    private const int PinErrorFileNotFound = 2;
    private const int PinErrorPathNotFound = 3;

#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Func<string, uint, uint>? TestHandleVolumeSerial { get; set; }
#endif

    [StructLayout(LayoutKind.Sequential)]
    private struct PinFileInformation
    {
        public uint FileAttributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME CreationTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastAccessTime;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWriteTime;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileForPin(string lpFileName, uint dwDesiredAccess,
        uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out PinFileInformation lpFileInformation);

    internal sealed class RestoreParentPins : IDisposable
    {
        private readonly List<SafeFileHandle> _handles;
        private int _disposed;

        internal RestoreParentPins(List<SafeFileHandle> handles) => _handles = handles;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            foreach (var handle in _handles) handle.Dispose();
            _handles.Clear();
        }
    }

    internal static RestoreParentPins? PinRestoreParents(IEnumerable<string> parents)
    {
        var handles = new List<SafeFileHandle>();
        var pinned = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var rawParent in parents)
            {
                if (string.IsNullOrWhiteSpace(rawParent) || !Path.IsPathFullyQualified(rawParent)
                    || rawParent.StartsWith(@"\\", StringComparison.Ordinal))
                    return FailPins(handles);
                string fullParent;
                try { fullParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawParent)); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return FailPins(handles);
                }
                if (fullParent.Length == 0 || !Path.IsPathFullyQualified(fullParent)
                    || fullParent.StartsWith(@"\\", StringComparison.Ordinal))
                    return FailPins(handles);

                var destinationVolume = VolumeIoGate.Shared.ResolveFresh(fullParent);
                if (!destinationVolume.HasPhysicalIdentity) return FailPins(handles);

                var chain = new List<string>();
                for (string? path = fullParent; path is not null; path = Path.GetDirectoryName(path))
                {
                    chain.Add(path);
                    if (string.Equals(path, Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase)) break;
                }
                chain.Reverse();

                uint? chainVolumeSerial = null;
                string? anchor = null;
                foreach (var path in chain)
                {
                    if (pinned.Contains(path))
                    {
                        anchor = path;
                        continue;
                    }
                    var handle = CreateFileForPin(path, PinReadAttributes | PinTraverse, PinShareReadWrite, IntPtr.Zero,
                        PinOpenExisting, PinBackupSemantics | PinOpenReparsePoint, IntPtr.Zero);
                    if (handle.IsInvalid)
                    {
                        int error = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        if (error is PinErrorFileNotFound or PinErrorPathNotFound) break;
                        return FailPins(handles);
                    }
                    if (!GetFileInformationByHandle(handle, out var info)
                        || (info.FileAttributes & PinAttributeDirectory) == 0
                        || (info.FileAttributes & PinAttributeReparsePoint) != 0)
                    {
                        handle.Dispose();
                        return FailPins(handles);
                    }
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
                    var handleVolumeSerial = TestHandleVolumeSerial?.Invoke(path, info.VolumeSerialNumber)
                        ?? info.VolumeSerialNumber;
#else
                    var handleVolumeSerial = info.VolumeSerialNumber;
#endif
                    if (chainVolumeSerial is null) chainVolumeSerial = handleVolumeSerial;
                    else if (chainVolumeSerial != handleVolumeSerial)
                    {
                        handle.Dispose();
                        return FailPins(handles);
                    }
                    pinned.Add(path);
                    handles.Add(handle);
                    anchor = path;
                }
                if (anchor is null
                    || (chainVolumeSerial is not null && chainVolumeSerial != destinationVolume.SerialNumber))
                    return FailPins(handles);

                var anchorVolume = VolumeIoGate.Shared.ResolveFresh(anchor);
                if (!anchorVolume.HasPhysicalIdentity
                    || !string.Equals(destinationVolume.Key, anchorVolume.Key, StringComparison.OrdinalIgnoreCase))
                    return FailPins(handles);
            }
            return new RestoreParentPins(handles);
        }
        catch (Exception)
        {
            return FailPins(handles);
        }
    }

    private static RestoreParentPins? FailPins(List<SafeFileHandle> handles)
    {
        foreach (var handle in handles) handle.Dispose();
        handles.Clear();
        return null;
    }

    // Match RestoreAsync's Shell properties and freeze its originalPaths filter.
    // New entries cannot expand the write set after admission.
    internal static Task<string[]> CaptureRestoreTargetsAsync(string[] roots, CancellationToken token)
    {
        var completion = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            object? shell = null, bin = null, items = null;
            try
            {
                var scope = new PathScope(ValidRoots(roots));
                using var reads = VolumeIoGate.Shared.AcquireReads(scope.Roots, token);
                var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application", true)!);
                bin = ((dynamic)shell!).NameSpace(10);
                items = ((dynamic)bin!).Items();
                for (int i = 0; i < (int)((dynamic)items).Count; i++)
                {
                    reads.Token.ThrowIfCancellationRequested();
                    object? entry = null;
                    try
                    {
                        entry = ((dynamic)items).Item(i);
                        string path = ((dynamic)entry!).Path;
                        if (!scope.Contains(path)) continue;
                        string parent = ((dynamic)entry).ExtendedProperty("System.Recycle.DeletedFrom");
                        string name = ((dynamic)entry).Name;
                        if (!Path.IsPathFullyQualified(parent) || string.IsNullOrWhiteSpace(name)
                            || name != Path.GetFileName(name) || name is "." or "..")
                            throw new IOException("Invalid original path.");
                        targets.Add(Path.GetFullPath(Path.Combine(parent, name)));
                    }
                    finally { Release(entry); }
                }
                completion.TrySetResult(targets.ToArray());
            }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally { Release(items); Release(bin); Release(shell); }
        }) { IsBackground = true, Name = "Purge-RecycleBin-Targets" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }

    internal static bool SafeRestoreParents(IEnumerable<string> parents)
    {
        try
        {
            var verified = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var parent in parents)
            {
                if (!Path.IsPathFullyQualified(parent) || parent.StartsWith(@"\\", StringComparison.Ordinal))
                    return false;
                var chain = new Stack<string>();
                for (string? path = parent; path is not null && !verified.Contains(path); path = Path.GetDirectoryName(path))
                    chain.Push(path);
                while (chain.TryPop(out var path))
                {
                    try
                    {
                        var attributes = File.GetAttributes(path);
                        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != FileAttributes.Directory)
                            return false;
                    }
                    catch (FileNotFoundException) { }
                    catch (DirectoryNotFoundException) { }
                    verified.Add(path);
                }
            }
            return true;
        }
        catch (Exception) { return false; }
    }
}
