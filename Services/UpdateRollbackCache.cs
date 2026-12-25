using System.Security.Cryptography;
using System.Text.Json;

namespace PurgeWin.Services;

// Each store contains at most one committed package. The pointer is replaced
// only after the new package and metadata have both been verified.
internal sealed class UpdateRollbackCache(string updatesFolder)
{
    private static readonly object Sync = new();
    internal sealed record Entry(string Version, string Name, long Size, string Sha256);
    private string Store(string name) => Path.Combine(updatesFolder, name);

    internal bool Save(string store, string path, string version, UpdateAsset asset)
    {
        lock (Sync) return SaveCore(store, path, version, asset);
    }

    private bool SaveCore(string store, string path, string version, UpdateAsset asset)
    {
        if (store is not ("current" or "candidate" or "rollback") || !IsValidName(asset.Name, version)
            || asset.Size <= 0 || asset.Size > 512L * 1024 * 1024 || asset.Sha256.Length != 64
            || !asset.Sha256.All(Uri.IsHexDigit)) return false;
        string root = Store(store);
        string id = Guid.NewGuid().ToString("N");
        string directory = Path.Combine(root, id);
        try
        {
            Directory.CreateDirectory(directory);
            string target = Path.Combine(directory, asset.Name);
            File.Copy(path, target);
            var entry = new Entry(version, asset.Name, asset.Size, asset.Sha256);
            if (!Verify(target, entry)) return false;
            File.WriteAllText(Path.Combine(directory, "metadata.json"), JsonSerializer.Serialize(entry));
            string pointer = Path.Combine(root, "active.txt");
            string temp = Path.Combine(root, id + ".tmp");
            File.WriteAllText(temp, id);
            File.Move(temp, pointer, overwrite: true);
            foreach (string other in Directory.EnumerateDirectories(root))
                if (!Path.GetFileName(other).Equals(id, StringComparison.Ordinal))
                    try { Directory.Delete(other, recursive: true); } catch { }
            return true;
        }
        catch { return false; }
        finally
        {
            // A failed save must never replace or remove the existing package.
            try
            {
                if (Directory.Exists(directory) && (!File.Exists(Path.Combine(root, "active.txt"))
                    || File.ReadAllText(Path.Combine(root, "active.txt")) != id)) Directory.Delete(directory, true);
            }
            catch { }
        }
    }

    internal (string Path, Entry Metadata)? GetVerified(string store)
    {
        lock (Sync) return GetVerifiedCore(store);
    }

    private (string Path, Entry Metadata)? GetVerifiedCore(string store)
    {
        if (store is not ("current" or "candidate" or "rollback")) return null;
        try
        {
            string root = Store(store);
            string id = File.ReadAllText(Path.Combine(root, "active.txt"));
            if (id.Length != 32 || !id.All(Uri.IsHexDigit)) return null;
            string directory = Path.Combine(root, id);
            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(Path.Combine(directory, "metadata.json")));
            if (entry is null || !IsValidName(entry.Name, entry.Version)) return null;
            string path = Path.Combine(directory, entry.Name);
            return Verify(path, entry) ? (path, entry) : null;
        }
        catch { return null; }
    }

    internal bool CopyVerified(string from, string to, string expectedVersion)
    {
        lock (Sync)
        {
            var found = GetVerifiedCore(from);
            if (found is null || UpdateRelease.CompareVersions(found.Value.Metadata.Version, expectedVersion) != 0) return false;
            var e = found.Value.Metadata;
            return SaveCore(to, found.Value.Path, e.Version, new UpdateAsset(e.Name, 1, e.Size, e.Sha256));
        }
    }

    internal void PromoteCandidate(string version)
    {
        lock (Sync)
        {
            if (!CopyVerified("candidate", "current", version)) return;
            try { Directory.Delete(Store("candidate"), recursive: true); } catch { }
        }
    }

    internal string? GetRollbackInstaller(string runningVersion)
    {
        var found = GetVerified("rollback");
        if (found is null) return null;
        try { return UpdateRelease.CompareVersions(found.Value.Metadata.Version, runningVersion) < 0 ? found.Value.Path : null; }
        catch { return null; }
    }

    internal bool TryLaunchRollback(string runningVersion, Action<string> launch)
    {
        lock (Sync)
        {
            string? path = GetRollbackInstaller(runningVersion);
            if (path is null) return false;
            launch(path);
            return true;
        }
    }

    private static bool IsValidName(string name, string version)
    {
        if (string.IsNullOrWhiteSpace(version) || name != Path.GetFileName(name)) return false;
        return new[] { "x64", "x86", "arm64" }.Any(arch => name == $"Purge-{version}-win-{arch}-Setup.exe");
    }

    private static bool Verify(string path, Entry entry)
    {
        if (entry.Size <= 0 || entry.Size > 512L * 1024 * 1024 || entry.Sha256 is null
            || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit)
            || !File.Exists(path) || new FileInfo(path).Length != entry.Size) return false;
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
