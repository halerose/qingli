using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Windows.ApplicationModel;
using Windows.Storage.Streams;

namespace PurgeWin.Services;

/// Resolves, extracts, and caches high-fidelity Windows application icons.
public static class AppIconService
{
    private static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Purge", "AppIcons");

    private const string IconCacheVersion = "v2";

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

    static AppIconService()
    {
        try { Directory.CreateDirectory(CacheDir); } catch { }
    }

    public static string? GetAppIconPath(string appKey, string appName, string? displayIcon, string? installLoc)
    {
        string hash = ComputeHash(IconCacheVersion + "|" + appKey + "|" + appName);
        string cachedPng = Path.Combine(CacheDir, $"{hash}.png");
        if (File.Exists(cachedPng)) return cachedPng;

        // 1. Extract from DisplayIcon registry entry
        if (!string.IsNullOrWhiteSpace(displayIcon))
        {
            var iconPath = CleanIconPath(displayIcon);
            if (TryExtractAndSave(iconPath, cachedPng)) return cachedPng;
        }

        // 2. Extract from InstallLocation executable
        if (!string.IsNullOrWhiteSpace(installLoc) && Directory.Exists(installLoc))
        {
            var exe = FindMainExe(installLoc, appName);
            if (exe != null && TryExtractAndSave(exe, cachedPng)) return cachedPng;
        }

        // 3. Extract from Start Menu shortcut (.lnk)
        var lnk = FindStartMenuShortcut(appName);
        if (lnk != null && TryExtractAndSave(lnk, cachedPng)) return cachedPng;

        // 4. Fallback: Check BrandIcons catalogue
        string? brand = FindBrandIcon(appName);
        if (brand != null && File.Exists(brand))
            return TryExtractAndSave(brand, cachedPng) ? cachedPng : brand;

        return null;
    }

    internal static string? GetStartupIconPath(string? sourcePath)
    {
        if (StartupScanPath.GetLocalPath(sourcePath) is not { } localPath
            || Path.GetExtension(localPath).ToLowerInvariant() is ".lnk" or ".url" or ".website" or ".appref-ms"
            || !File.Exists(localPath))
            return null;

        // Keep executable icons separate from previously cached shortcut icons.
        var cachePath = Path.Combine(CacheDir, $"{ComputeHash(IconCacheVersion + "|startup-file:" + localPath)}.png");
        return File.Exists(cachePath) || TryExtractAndSave(localPath, cachePath) ? cachePath : null;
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
        const int artworkSize = 84;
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

    private static bool TryExtractAndSave(string sourcePath, string targetPng)
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath)) return false;
        try
        {
            var ext = Path.GetExtension(sourcePath).ToLowerInvariant();
            if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
            {
                using var stream = new MemoryStream(File.ReadAllBytes(sourcePath));
                using var bitmap = new Bitmap(stream);
                return SaveNormalizedIcon(bitmap, targetPng);
            }
            if (ext is ".ico")
            {
                using var ico = new Icon(sourcePath, 64, 64);
                using var bitmap = ico.ToBitmap();
                return SaveNormalizedIcon(bitmap, targetPng);
            }

            using var extracted = Icon.ExtractAssociatedIcon(sourcePath);
            if (extracted is null) return false;
            using var extractedBitmap = extracted.ToBitmap();
            return SaveNormalizedIcon(extractedBitmap, targetPng);
        }
        catch { return false; }
    }

    private static bool SaveNormalizedIcon(Bitmap source, string targetPng)
    {
        int left = source.Width, top = source.Height, right = -1, bottom = -1;
        for (int y = 0; y < source.Height; y++)
        {
            for (int x = 0; x < source.Width; x++)
            {
                if (source.GetPixel(x, y).A < 16) continue;
                left = Math.Min(left, x);
                top = Math.Min(top, y);
                right = Math.Max(right, x);
                bottom = Math.Max(bottom, y);
            }
        }
        var bounds = right >= left && bottom >= top
            ? Rectangle.FromLTRB(left, top, right + 1, bottom + 1)
            : new Rectangle(0, 0, source.Width, source.Height);
        const int canvasSize = 64;
        const int artworkSize = 56;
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
            graphics.DrawImage(source, destination, bounds, GraphicsUnit.Pixel);
        }
        image.Save(targetPng, ImageFormat.Png);
        return true;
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

    private static string? FindStartMenuShortcut(string appName)
    {
        string[] searchDirs =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms),
            Environment.GetFolderPath(Environment.SpecialFolder.Programs)
        ];
        string cleanName = Regex.Replace(appName, @"[^a-zA-Z0-9]", "");
        foreach (var d in searchDirs)
        {
            if (!Directory.Exists(d)) continue;
            try
            {
                var lnks = Directory.GetFiles(d, "*.lnk", SearchOption.AllDirectories);
                var match = lnks.FirstOrDefault(l =>
                    Path.GetFileNameWithoutExtension(l).Contains(cleanName, StringComparison.OrdinalIgnoreCase)
                    || appName.Contains(Path.GetFileNameWithoutExtension(l), StringComparison.OrdinalIgnoreCase));
                if (match != null) return match;
            }
            catch { }
        }
        return null;
    }

    private static string ComputeHash(string text)
    {
        using var md5 = MD5.Create();
        var bytes = md5.ComputeHash(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
