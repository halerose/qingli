using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Windows.ApplicationModel;
using Windows.Storage.Streams;

namespace PurgeWin.Services;

/// Resolves and extracts high-fidelity Windows application icons.
public static class AppIconService
{
    private const uint IconReadData = 0x00000001;
    private const uint IconReadAttributes = 0x0080;
    private const uint IconShareReadWriteDelete = 0x00000001 | 0x00000002 | 0x00000004;
    private const uint IconOpenExisting = 3;
    private const uint IconBackupSemantics = 0x02000000;
    private const uint IconOpenReparsePoint = 0x00200000;
    private const uint IconAttributeDirectory = 0x00000010;
    private const uint IconAttributeReparsePoint = 0x00000400;
    private const uint IconVolumeNameDos = 0x00000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct IconFileInformation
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
    private static extern SafeFileHandle CreateIconFileHandle(string lpFileName, uint dwDesiredAccess,
        uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition,
        uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle hFile, out IconFileInformation lpFileInformation);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle hFile, StringBuilder lpszFilePath,
        uint cchFilePath, uint dwFlags);

    private sealed class IconPathGuard
    {
        private readonly PathScope _scope;
        private readonly List<VolumeIdentity> _volumes = [];

        internal IconPathGuard(PathScope scope)
        {
            _scope = scope;
            foreach (var root in scope.Roots)
            {
                var volume = VolumeIoGate.Shared.ResolveFresh(root);
                if (volume.HasPhysicalIdentity && !_volumes.Any(existing => SamePhysicalVolume(existing, volume)))
                    _volumes.Add(volume);
            }
        }

        internal bool AllowsLocalPath(string path, bool requireDirectory = false)
        {
            if (_volumes.Count == 0) return false;
            var normalized = PathScope.Normalize(path);
            if (normalized is null || normalized.StartsWith(@"\\", StringComparison.Ordinal)) return false;
            if (!_scope.Allows(normalized)) return false;
            if (PathExpander.HasReparsePointAncestor(normalized) || PathExpander.IsReparsePoint(normalized))
                return false;
            if (requireDirectory && !Directory.Exists(normalized)) return false;
            var volume = VolumeIoGate.Shared.ResolveFresh(normalized);
            return volume.HasPhysicalIdentity
                && _volumes.Any(allowed => SamePhysicalVolume(allowed, volume));
        }

        internal bool TryOpenVerifiedFile(string path, out string fullPath, out SafeFileHandle handle)
        {
            fullPath = "";
            handle = null!;
            if (!AllowsLocalPath(path)) return false;
            var normalized = PathScope.Normalize(path)!;
            if (!File.Exists(normalized)) return false;
            var candidate = CreateIconFileHandle(normalized, IconReadData | IconReadAttributes,
                IconShareReadWriteDelete, IntPtr.Zero, IconOpenExisting,
                IconBackupSemantics | IconOpenReparsePoint, IntPtr.Zero);
            if (candidate.IsInvalid)
            {
                candidate.Dispose();
                return false;
            }
            var keep = false;
            try
            {
                if (!GetFileInformationByHandle(candidate, out var info)
                    || (info.FileAttributes & IconAttributeDirectory) != 0
                    || (info.FileAttributes & IconAttributeReparsePoint) != 0)
                    return false;
                var finalPath = ReadFinalPath(candidate);
                if (finalPath is null) return false;
                var finalVolume = VolumeIoGate.Shared.ResolveFresh(finalPath);
                if (!finalVolume.HasPhysicalIdentity
                    || !_volumes.Any(allowed => SamePhysicalVolume(allowed, finalVolume)))
                    return false;
                fullPath = normalized;
                handle = candidate;
                keep = true;
                return true;
            }
            finally
            {
                if (!keep) candidate.Dispose();
            }
        }

        private static string? ReadFinalPath(SafeFileHandle handle)
        {
            int capacity = 512;
            while (capacity <= 32768)
            {
                var buffer = new StringBuilder(capacity);
                var length = GetFinalPathNameByHandleW(handle, buffer, (uint)capacity, IconVolumeNameDos);
                if (length == 0) return null;
                if (length < capacity)
                {
                    var value = buffer.ToString();
                    if (value.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return null;
                    if (value.StartsWith(@"\\?\", StringComparison.Ordinal)) value = value[4..];
                    return PathScope.Normalize(value);
                }
                capacity = Math.Min(capacity * 2, 32768);
            }
            return null;
        }
    }

    private static bool SamePhysicalVolume(VolumeIdentity left, VolumeIdentity right) =>
        left.HasPhysicalIdentity && right.HasPhysicalIdentity
        && left.SerialNumber == right.SerialNumber
        && string.Equals(VolumeSpaceSampler.NormalizeVolumeGuid(left.VolumeGuid),
            VolumeSpaceSampler.NormalizeVolumeGuid(right.VolumeGuid), StringComparison.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> BrandAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["code"] = "vscode", ["visualstudiocode"] = "vscode",
        ["githubdesktop"] = "github", ["git"] = "git",
        ["edge"] = "edge", ["msedge"] = "edge",
        ["chrome"] = "googlechrome", ["googlechrome"] = "googlechrome",
        ["firefox"] = "firefox", ["brave"] = "brave", ["opera"] = "opera",
        ["spotify"] = "spotify", ["discord"] = "discord",
        ["telegram"] = "telegram", ["slack"] = "slack",
        ["notion"] = "notion", ["figma"] = "figma",
        ["docker"] = "docker", ["python"] = "python",
        ["androidstudio"] = "androidstudio", ["zoom"] = "zoom",
        ["vlc"] = "vlc", ["obsidian"] = "obsidian",
        ["postman"] = "postman", ["insomnia"] = "insomnia"
    };

    // A scan is a reader. Keep extracted icons in the result instead of
    // upgrading to a writer on the user's AppData drive.
    internal static byte[]? ReadAppIcon(string appName, string? displayIcon, string? installLoc, PathScope scope)
    {
        var guard = new IconPathGuard(scope);
        if (!string.IsNullOrWhiteSpace(displayIcon))
        {
            var icon = CleanIconPath(displayIcon);
            if (TryExtract(icon, guard) is { } bytes) return bytes;
        }
        if (!string.IsNullOrWhiteSpace(installLoc) && guard.AllowsLocalPath(installLoc, requireDirectory: true)
            && FindMainExe(installLoc, appName) is { } exe && TryExtract(exe, guard) is { } installed)
            return installed;
        if (FindStartMenuShortcut(appName, guard) is { } shortcut && TryExtract(shortcut, guard) is { } menu)
            return menu;
        return guard.AllowsLocalPath(AppContext.BaseDirectory, requireDirectory: true) && FindBrandIcon(appName) is { } brand
            ? TryExtract(brand, guard) : null;
    }

    internal static byte[]? ReadStartupIcon(string? sourcePath, PathScope scope)
    {
        if (StartupScanPath.GetLocalPath(sourcePath) is not { } localPath
            || Path.GetExtension(localPath).ToLowerInvariant() is ".lnk" or ".url" or ".website" or ".appref-ms")
            return null;
        return TryExtract(localPath, new IconPathGuard(scope));
    }

    internal static async Task<byte[]?> ReadPackagedIconAsync(Package package, string? applicationId, CancellationToken token)
    {
        var size = new Windows.Foundation.Size(64, 64);
        if (!string.IsNullOrWhiteSpace(applicationId))
        {
            try
            {
                var appUserModelId = $"{package.Id.FamilyName}!{applicationId}";
                var displayInfo = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
                    ? AppInfo.GetFromAppUserModelId(appUserModelId)?.DisplayInfo
                    : (await package.GetAppListEntriesAsync().AsTask(token))
                        .FirstOrDefault(entry => entry.AppUserModelId == appUserModelId)?.DisplayInfo;
                if (displayInfo is not null && await ReadLogoAsync(displayInfo.GetLogo(size), token) is { } bytes)
                    return bytes;
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                // Some helper applications have no separately resolvable logo.
            }
        }

        try
        {
            var logo = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)
                ? package.GetLogoAsRandomAccessStreamReference(size)
                : RandomAccessStreamReference.CreateFromUri(package.Logo);
            return await ReadLogoAsync(logo, token);
        }
        catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private static async Task<byte[]?> ReadLogoAsync(RandomAccessStreamReference? logo, CancellationToken token)
    {
        if (logo is null) return null;
        using var source = await logo.OpenReadAsync().AsTask(token);
        if (source.Size is 0 or > 1024 * 1024) return null;
        using var input = source.AsStreamForRead();
        using var buffer = new MemoryStream((int)source.Size);
        await input.CopyToAsync(buffer, token);
        token.ThrowIfCancellationRequested();
        buffer.Position = 0;
        return NormalizePackagedLogo(buffer);
    }

    private static byte[]? NormalizePackagedLogo(MemoryStream source)
    {
        using var logo = new Bitmap(source);
        if (logo.Width > 1024 || logo.Height > 1024) return source.ToArray();

        int left = logo.Width, top = logo.Height, right = -1, bottom = -1;
        for (int y = 0; y < logo.Height; y++)
        {
            for (int x = 0; x < logo.Width; x++)
            {
                if (logo.GetPixel(x, y).A < 16) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        }
        if (right < left || bottom < top) return null;

        // Package tile assets include transparent margins. Retain one edge pixel for antialiasing.
        var bounds = Rectangle.FromLTRB(Math.Max(0, left - 1), Math.Max(0, top - 1),
            Math.Min(logo.Width, right + 2), Math.Min(logo.Height, bottom + 2));
        const int canvasSize = 96;
        const int artworkSize = 90;
        double scale = (double)artworkSize / Math.Max(bounds.Width, bounds.Height);
        int width = Math.Max(1, (int)Math.Round(bounds.Width * scale));
        int height = Math.Max(1, (int)Math.Round(bounds.Height * scale));
        var destination = new Rectangle((canvasSize - width) / 2, (canvasSize - height) / 2, width, height);

        using var image = new Bitmap(canvasSize, canvasSize, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(image))
        {
            graphics.CompositingMode = CompositingMode.SourceCopy;
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;
            graphics.DrawImage(logo, destination, bounds, GraphicsUnit.Pixel);
        }
        using var png = new MemoryStream();
        image.Save(png, ImageFormat.Png);
        return png.ToArray();
    }

    private static string? FindBrandIcon(string appName)
    {
        string clean = Regex.Replace(appName.ToLowerInvariant(), @"[^a-z0-9]", "");
        foreach (var (alias, target) in BrandAliases)
        {
            if (clean.Contains(alias, StringComparison.OrdinalIgnoreCase))
            {
                var file = BrandIconResolver.Resolve(target);
                if (file != null) return file;
            }
        }
        return null;
    }

    private static string CleanIconPath(string raw)
    {
        var cleaned = raw.Trim('"', ' ');
        int comma = cleaned.LastIndexOf(',');
        if (comma > 2) cleaned = cleaned[..comma].Trim('"', ' ');
        return Environment.ExpandEnvironmentVariables(cleaned);
    }

    private static byte[]? TryExtract(string sourcePath, IconPathGuard guard, int depth = 0)
    {
        if (depth > 2) return null;
        if (!guard.TryOpenVerifiedFile(sourcePath, out var fullPath, out var handle)) return null;
        try
        {
            var ext = Path.GetExtension(fullPath).ToLowerInvariant();
            if (ext == ".lnk")
            {
                var target = StartupShortcut.GetTargetPath(fullPath);
                return target is null ? null : TryExtract(target, guard, depth + 1);
            }
            if (ext == ".png")
            {
                using var file = new FileStream(handle, FileAccess.Read, 4096, isAsync: false);
                if (file.Length > 1024 * 1024) return null;
                using var data = new MemoryStream();
                file.CopyTo(data);
                data.Position = 0;
                return NormalizePackagedLogo(data);
            }
            if (ext == ".ico")
            {
                using var file = new FileStream(handle, FileAccess.Read, 4096, isAsync: false);
                if (file.Length > 4 * 1024 * 1024) return null;
                using var data = new MemoryStream();
                file.CopyTo(data);
                data.Position = 0;
                using var icon = new Icon(data, 64, 64);
                using var bitmap = icon.ToBitmap();
                using var png = new MemoryStream();
                bitmap.Save(png, ImageFormat.Png);
                return png.ToArray();
            }
            using var associated = Icon.ExtractAssociatedIcon(fullPath);
            if (associated is null) return null;
            using var extracted = associated.ToBitmap();
            using var output = new MemoryStream();
            extracted.Save(output, ImageFormat.Png);
            return output.ToArray();
        }
        catch { return null; }
        finally { handle.Dispose(); }
    }

    private static string? FindMainExe(string dir, string appName)
    {
        try
        {
            string cleanName = Regex.Replace(appName, @"[^a-zA-Z0-9]", "");
            var exes = Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly);
            var best = exes.FirstOrDefault(e => Path.GetFileNameWithoutExtension(e)
                .Equals(cleanName, StringComparison.OrdinalIgnoreCase))
                ?? exes.FirstOrDefault(e => appName.Contains(Path.GetFileNameWithoutExtension(e), StringComparison.OrdinalIgnoreCase))
                ?? exes.OrderByDescending(e => new FileInfo(e).Length).FirstOrDefault();
            return best;
        }
        catch { return null; }
    }

    private static string? FindStartMenuShortcut(string appName, IconPathGuard guard)
    {
        string[] searchDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs, Environment.SpecialFolderOption.DoNotVerify)
        ];
        string cleanName = Regex.Replace(appName, @"[^a-zA-Z0-9]", "");
        foreach (var d in searchDirs)
        {
            if (!guard.AllowsLocalPath(d, requireDirectory: true)) continue;
            try
            {
                var lnks = Directory.GetFiles(d, "*.lnk", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint });
                var match = lnks.FirstOrDefault(l =>
                    Path.GetFileNameWithoutExtension(l).Contains(cleanName, StringComparison.OrdinalIgnoreCase)
                    || appName.Contains(Path.GetFileNameWithoutExtension(l), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            catch { }
        }
        return null;
    }
}
