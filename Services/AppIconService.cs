using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Windows.ApplicationModel;
using Windows.Storage.Streams;

namespace PurgeWin.Services;

/// Resolves and extracts high-fidelity Windows application icons.
public static class AppIconService
{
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
        if (!string.IsNullOrWhiteSpace(displayIcon))
        {
            var icon = CleanIconPath(displayIcon);
            if (scope.Allows(icon) && TryExtract(icon) is { } bytes) return bytes;
        }
        if (!string.IsNullOrWhiteSpace(installLoc) && scope.Allows(installLoc)
            && FindMainExe(installLoc, appName) is { } exe && TryExtract(exe) is { } installed)
            return installed;
        if (FindStartMenuShortcut(appName, scope) is { } shortcut && TryExtract(shortcut) is { } menu)
            return menu;
        return scope.Allows(AppContext.BaseDirectory) && FindBrandIcon(appName) is { } brand
            ? TryExtract(brand) : null;
    }

    internal static byte[]? ReadStartupIcon(string? sourcePath)
    {
        if (StartupScanPath.GetLocalPath(sourcePath) is not { } localPath
            || Path.GetExtension(localPath).ToLowerInvariant() is ".lnk" or ".url" or ".website" or ".appref-ms")
            return null;
        return TryExtract(localPath);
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

    private static byte[]? TryExtract(string sourcePath)
    {
        if (!File.Exists(sourcePath)) return null;
        try
        {
            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (ext == ".png")
            {
                using var file = File.OpenRead(sourcePath);
                if (file.Length > 1024 * 1024) return null;
                using var data = new MemoryStream();
                file.CopyTo(data);
                data.Position = 0;
                return NormalizePackagedLogo(data);
            }
            using var icon = ext == ".ico" ? new Icon(sourcePath, 64, 64) : Icon.ExtractAssociatedIcon(sourcePath);
            if (icon is null) return null;
            using var bitmap = icon.ToBitmap();
            using var png = new MemoryStream();
            bitmap.Save(png, ImageFormat.Png);
            return png.ToArray();
        }
        catch { return null; }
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

    private static string? FindStartMenuShortcut(string appName, PathScope scope)
    {
        string[] searchDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms, Environment.SpecialFolderOption.DoNotVerify),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs, Environment.SpecialFolderOption.DoNotVerify)
        ];
        string cleanName = Regex.Replace(appName, @"[^a-zA-Z0-9]", "");
        foreach (var d in searchDirs)
        {
            if (!scope.Allows(d) || !Directory.Exists(d)) continue;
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
