using System.Runtime.InteropServices;
using System.Text;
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
    private const uint PinVolumeNameGuid = 0x00000001;

#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Func<string, uint, uint>? TestHandleVolumeSerial { get; set; }
    internal static Func<string, string?, string?>? TestHandleVolumeGuid { get; set; }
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

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeName { public ushort Length, MaximumLength; public IntPtr Buffer; }
    [StructLayout(LayoutKind.Sequential)]
    private struct DirectoryAttributes
    {
        public int Length;
        public IntPtr RootDirectory, ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor, SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatus { public IntPtr Status, Information; }

    [DllImport("ntdll.dll")]
    private static extern int NtCreateFile(out SafeFileHandle handle, uint access,
        ref DirectoryAttributes attributes, out IoStatus status,
        IntPtr allocation, uint fileAttributes, uint share, uint disposition, uint options,
        IntPtr ea, uint eaLength);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileDispositionInfo { public byte DeleteFile; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass,
        ref FileDispositionInfo disposition, uint size);

#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
    internal static Action<string>? TestBeforeCreateDirectory { get; set; }
    internal static Action<string>? TestBeforeRemoveDirectory { get; set; }
#endif

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out PinFileInformation lpFileInformation);

    [DllImport("kernel32.dll", EntryPoint = "GetFinalPathNameByHandleW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleForPin(SafeFileHandle hFile, StringBuilder lpszFilePath,
        uint cchFilePath, uint dwFlags);

    private readonly record struct PinnedHandleVolume(string VolumeGuid, uint SerialNumber);

    internal sealed class RestoreParentPins : IDisposable
    {
        private readonly List<SafeFileHandle> _handles;
        private readonly Dictionary<SafeFileHandle, string> _createdDirectories;
        private int _disposed;

        internal RestoreParentPins(List<SafeFileHandle> handles, Dictionary<SafeFileHandle, string> createdDirectories)
        {
            _handles = handles;
            _createdDirectories = createdDirectories;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            // A child must close before its parent can become empty. Every ancestor
            // stays pinned until the last child has been disposed.
            for (int i = _handles.Count - 1; i >= 0; i--)
            {
                var handle = _handles[i];
                if (_createdDirectories.TryGetValue(handle, out var path))
                {
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
                    TestBeforeRemoveDirectory?.Invoke(path);
#endif
                    var disposition = new FileDispositionInfo { DeleteFile = 1 };
                    if (!SetFileInformationByHandle(handle, 4, ref disposition, (uint)Marshal.SizeOf<FileDispositionInfo>()))
                    {
                        int error = Marshal.GetLastWin32Error();
                        // ERROR_DIR_NOT_EMPTY is normal after a successful restore.
                        // Never retry by path, even on unexpected failures.
                        if (error != 145) System.Diagnostics.Trace.TraceWarning($"Restore directory retained (Win32 {error}).");
                    }
                }
                handle.Dispose();
            }
            _handles.Clear();
            _createdDirectories.Clear();
        }
    }

    internal static RestoreParentPins? PinRestoreParents(IEnumerable<string> parents,
        IReadOnlyList<VolumeIdentity> admittedVolumes)
    {
        if (admittedVolumes is null || admittedVolumes.Count == 0
            || admittedVolumes.Any(volume => !volume.HasPhysicalIdentity))
            return null;
        var handles = new List<SafeFileHandle>();
        var createdDirectories = new Dictionary<SafeFileHandle, string>();
        var pinned = new Dictionary<string, (SafeFileHandle Handle, PinnedHandleVolume Volume)>(
            StringComparer.OrdinalIgnoreCase);
        var parentResults = new List<(string Parent, PinnedHandleVolume Volume)>();
        try
        {
            foreach (var rawParent in parents)
            {
                if (string.IsNullOrWhiteSpace(rawParent) || !Path.IsPathFullyQualified(rawParent)
                    || rawParent.StartsWith(@"\\", StringComparison.Ordinal))
                    return FailPins(handles, createdDirectories);
                string fullParent;
                try { fullParent = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rawParent)); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    return FailPins(handles, createdDirectories);
                }
                if (fullParent.Length == 0 || !Path.IsPathFullyQualified(fullParent)
                    || fullParent.StartsWith(@"\\", StringComparison.Ordinal))
                    return FailPins(handles, createdDirectories);

                var destinationVolume = VolumeIoGate.Shared.ResolveFresh(fullParent);
                if (!destinationVolume.HasPhysicalIdentity
                    || !IsAdmittedVolume(destinationVolume.VolumeGuid, destinationVolume.SerialNumber, admittedVolumes))
                    return FailPins(handles, createdDirectories);

                var chain = new List<string>();
                for (string? path = fullParent; path is not null; path = Path.GetDirectoryName(path))
                {
                    chain.Add(path);
                    if (string.Equals(path, Path.GetPathRoot(path), StringComparison.OrdinalIgnoreCase)) break;
                }
                chain.Reverse();

                PinnedHandleVolume? chainVolume = null;
                string? anchor = null;
                foreach (var path in chain)
                {
                    if (pinned.TryGetValue(path, out var shared))
                    {
                        if (chainVolume is not null && !SamePinnedVolume(chainVolume.Value, shared.Volume))
                            return FailPins(handles, createdDirectories);
                        chainVolume = shared.Volume;
                        anchor = path;
                        continue;
                    }

                    var handle = CreateFileForPin(path, PinReadAttributes | PinTraverse, PinShareReadWrite, IntPtr.Zero,
                        PinOpenExisting, PinBackupSemantics | PinOpenReparsePoint, IntPtr.Zero);
                    if (handle.IsInvalid)
                    {
                        int error = Marshal.GetLastWin32Error();
                        handle.Dispose();
                        if (error is not (PinErrorFileNotFound or PinErrorPathNotFound))
                            return FailPins(handles, createdDirectories);
                        var previous = Path.GetDirectoryName(path);
                        if (previous is null || !pinned.ContainsKey(previous))
                            return FailPins(handles, createdDirectories);
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
                        TestBeforeCreateDirectory?.Invoke(path);
#endif
                        handle = CreatePinnedDirectory(pinned[previous].Handle, Path.GetFileName(path));
                        createdDirectories.Add(handle, path);
                    }

                    handles.Add(handle);
                    if (!GetFileInformationByHandle(handle, out var info)
                        || !TryReadHandleVolume(path, handle, info, out var handleVolume)
                        || (chainVolume is not null && !SamePinnedVolume(chainVolume.Value, handleVolume)))
                        return FailPins(handles, createdDirectories);
                    chainVolume = handleVolume;
                    pinned.Add(path, (handle, handleVolume));
                    anchor = path;
                }
                if (anchor is null || chainVolume is null
                    || !string.Equals(anchor, fullParent, StringComparison.OrdinalIgnoreCase)
                    || !PinnedMatchesVolume(chainVolume.Value, destinationVolume))
                    return FailPins(handles, createdDirectories);
                parentResults.Add((fullParent, chainVolume.Value));
            }

            // Handles stay locked while every final parent volume is re-checked
            // against the write lease and the current drive-letter mapping.
            foreach (var (fullParent, pinnedVolume) in parentResults)
            {
                if (!IsAdmittedVolume(pinnedVolume.VolumeGuid, pinnedVolume.SerialNumber, admittedVolumes))
                    return FailPins(handles, createdDirectories);
                var fresh = VolumeIoGate.Shared.ResolveFresh(fullParent);
                if (!fresh.HasPhysicalIdentity
                    || !IsAdmittedVolume(fresh.VolumeGuid, fresh.SerialNumber, admittedVolumes)
                    || !PinnedMatchesVolume(pinnedVolume, fresh))
                    return FailPins(handles, createdDirectories);
            }
            return new RestoreParentPins(handles, createdDirectories);
        }
        catch (Exception)
        {
            return FailPins(handles, createdDirectories);
        }
    }

    private static bool TryReadHandleVolume(string path, SafeFileHandle handle, PinFileInformation info,
        out PinnedHandleVolume volume)
    {
        volume = default;
        if ((info.FileAttributes & PinAttributeDirectory) == 0
            || (info.FileAttributes & PinAttributeReparsePoint) != 0)
            return false;
        var guid = ReadFinalVolumeGuid(handle);
#if PURGE_CONSOLE_TEST || PURGE_UX_TEST
        if (TestHandleVolumeGuid is { } testGuid) guid = testGuid(path, guid);
        var serial = TestHandleVolumeSerial?.Invoke(path, info.VolumeSerialNumber) ?? info.VolumeSerialNumber;
#else
        var serial = info.VolumeSerialNumber;
#endif
        if (string.IsNullOrWhiteSpace(guid) || serial == 0) return false;
        volume = new PinnedHandleVolume(guid, serial);
        return true;
    }

    private static string? ReadFinalVolumeGuid(SafeFileHandle handle)
    {
        const int initialCapacity = 512;
        var buffer = new StringBuilder(initialCapacity);
        var length = GetFinalPathNameByHandleForPin(handle, buffer, (uint)initialCapacity, PinVolumeNameGuid);
        if (length == 0) return null;
        if (length >= initialCapacity)
        {
            buffer = new StringBuilder((int)length + 1);
            length = GetFinalPathNameByHandleForPin(handle, buffer, (uint)buffer.Capacity, PinVolumeNameGuid);
            if (length == 0) return null;
        }
        var path = buffer.ToString();
        if (!path.StartsWith(@"\\?\Volume{", StringComparison.OrdinalIgnoreCase)) return null;
        int close = path.IndexOf('}');
        if (close < 0) return null;
        return path[..(close + 1)];
    }

    private static bool IsAdmittedVolume(string? volumeGuid, uint serialNumber,
        IReadOnlyList<VolumeIdentity> admittedVolumes)
    {
        var normalized = VolumeSpaceSampler.NormalizeVolumeGuid(volumeGuid);
        if (string.IsNullOrWhiteSpace(normalized) || serialNumber == 0) return false;
        foreach (var volume in admittedVolumes)
        {
            if (!volume.HasPhysicalIdentity || volume.SerialNumber != serialNumber) continue;
            if (string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(volume.VolumeGuid), normalized,
                    StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool PinnedMatchesVolume(PinnedHandleVolume pinned, VolumeIdentity volume) =>
        volume.HasPhysicalIdentity && pinned.SerialNumber == volume.SerialNumber
        && string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(pinned.VolumeGuid),
            VolumeSpaceSampler.NormalizeVolumeGuid(volume.VolumeGuid), StringComparison.OrdinalIgnoreCase);

    private static bool SamePinnedVolume(PinnedHandleVolume left, PinnedHandleVolume right) =>
        left.SerialNumber == right.SerialNumber
        && string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(left.VolumeGuid),
            VolumeSpaceSampler.NormalizeVolumeGuid(right.VolumeGuid), StringComparison.OrdinalIgnoreCase);

    // FILE_CREATE returns the new directory and its DELETE-capable pin atomically.
    // A competing creator (including a junction) wins the name or loses it, never
    // becomes an object owned by our rollback.
    private static SafeFileHandle CreatePinnedDirectory(SafeFileHandle parent, string leaf)
    {
        var name = new UnicodeName
        {
            Length = checked((ushort)(leaf.Length * 2)),
            MaximumLength = checked((ushort)((leaf.Length + 1) * 2)),
            Buffer = Marshal.StringToHGlobalUni(leaf)
        };
        var attributes = new DirectoryAttributes
        {
            Length = Marshal.SizeOf<DirectoryAttributes>(), RootDirectory = parent.DangerousGetHandle(),
            ObjectName = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeName>()), Attributes = 0x40
        };
        try
        {
            Marshal.StructureToPtr(name, attributes.ObjectName, false);
            int status = NtCreateFile(out var handle, PinReadAttributes | PinTraverse | 0x10000,
                ref attributes, out _, IntPtr.Zero, 0, PinShareReadWrite, 2, 1 | PinOpenReparsePoint, IntPtr.Zero, 0);
            GC.KeepAlive(parent);
            if (status >= 0 && !handle.IsInvalid) return handle;
            handle.Dispose();
            throw new IOException($"Directory creation failed ({status:X8}).");
        }
        finally
        {
            Marshal.FreeHGlobal(attributes.ObjectName);
            Marshal.FreeHGlobal(name.Buffer);
        }
    }

    private static RestoreParentPins? FailPins(List<SafeFileHandle> handles, Dictionary<SafeFileHandle, string> createdDirectories)
    {
        new RestoreParentPins(handles, createdDirectories).Dispose();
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
