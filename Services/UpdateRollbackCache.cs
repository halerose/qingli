using System.Security.Cryptography;
using System.Text.Json;

namespace PurgeWin.Services;

// Each store contains at most one committed package. The pointer is replaced
// only after the new package and metadata have both been verified.
internal sealed class UpdateRollbackCache(string updatesFolder)
{
    private static readonly object Sync = new();

    internal sealed class Entry
    {
        public Entry() { }
        public string Version { get; set; } = "";
        public string Name { get; set; } = "";
        public long Size { get; set; }
        public string Sha256 { get; set; } = "";
        public string? Channel { get; set; }
        public string? Architecture { get; set; }
    }

    private string Store(string name) => Path.Combine(updatesFolder, name);

    internal bool Save(string store, string path, string version, UpdateAsset asset,
        UpdateChannel? channel = null, string? architecture = null)
    {
        lock (Sync)
        {
            if (asset.Size <= 0 || asset.Size > UpdateRelease.MaxAssetSize
                || asset.Sha256 is not { Length: 64 } || !asset.Sha256.All(Uri.IsHexDigit)
                || !UpdateVersion.TryParse(version, out var parsed)) return false;
            UpdateChannel effectiveChannel = channel ?? parsed.Channel;
            if (effectiveChannel != parsed.Channel) return false;
            string effectiveArchitecture = architecture
                ?? (UpdateFilePolicy.TryGetSetupArchitecture(asset.Name, out var inferred) ? inferred : "");
            var entry = CreateEntry(asset.Name, asset.Size, asset.Sha256, parsed, effectiveChannel, effectiveArchitecture);
            return SaveCore(store, path, entry);
        }
    }

    private bool SaveCore(string store, string sourcePath, Entry entry)
    {
        if (store is not ("current" or "candidate" or "rollback")) return false;
        if (!TryValidateEntry(entry, out var version, out var channel, out var architecture)) return false;
        if (entry.Size <= 0 || entry.Size > UpdateRelease.MaxAssetSize || entry.Sha256 is null
            || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit)) return false;
        var normalized = CreateEntry(entry.Name, entry.Size, entry.Sha256, version, channel, architecture);
        string root = Store(store);
        string id = Guid.NewGuid().ToString("N");
        string directory = Path.Combine(root, id);
        try
        {
            Directory.CreateDirectory(directory);
            string target = Path.Combine(directory, normalized.Name);
            File.Copy(sourcePath, target);
            if (!Verify(target, normalized, version)) return false;
            File.WriteAllText(Path.Combine(directory, "metadata.json"), JsonSerializer.Serialize(normalized));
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
            string id = File.ReadAllText(Path.Combine(root, "active.txt")).Trim();
            if (id.Length != 32 || !id.All(Uri.IsHexDigit)) return null;
            string directory = Path.Combine(root, id);
            var entry = JsonSerializer.Deserialize<Entry>(File.ReadAllText(Path.Combine(directory, "metadata.json")));
            if (entry is null || !TryValidateEntry(entry, out var version, out var channel, out var architecture))
                return null;
            string path = Path.Combine(directory, entry.Name);
            var normalized = CreateEntry(entry.Name, entry.Size, entry.Sha256, version, channel, architecture);
            return Verify(path, normalized, version) ? (path, normalized) : null;
        }
        catch { return null; }
    }

    internal bool CopyVerified(string from, string to, string expectedVersion,
        UpdateChannel? expectedChannel = null, string? expectedArchitecture = null)
    {
        lock (Sync)
        {
            try { return CopyVerifiedCore(from, to, expectedVersion, expectedChannel, expectedArchitecture); }
            catch { return false; }
        }
    }

    private bool CopyVerifiedCore(string from, string to, string expectedVersion,
        UpdateChannel? expectedChannel, string? expectedArchitecture)
    {
        var found = GetVerifiedCore(from);
        if (found is null) return false;
        var metadata = found.Value.Metadata;
        var expected = UpdateVersion.Parse(expectedVersion);
        var actual = UpdateVersion.Parse(metadata.Version);
        if (!actual.EqualsExactBuild(expected)) return false;
        var channel = ParseStoredChannel(metadata.Channel);
        if (expectedChannel is { } requiredChannel && channel != requiredChannel) return false;
        if (expectedArchitecture is not null
            && !string.Equals(metadata.Architecture, expectedArchitecture, StringComparison.OrdinalIgnoreCase)) return false;
        return SaveCore(to, found.Value.Path, metadata);
    }

    internal void PromoteCandidate(string version)
    {
        string fullVersion = version;
        string architecture = UpdateService.CurrentArchitecture;
        if (UpdateVersion.TryParse(version, out var requested)
            && UpdateVersion.TryParse(UpdateService.CurrentInformationalVersion, out var current)
            && current.IsBetaChannelBuild && current.CoreEquals(requested))
            fullVersion = current.Display;
        PromoteCandidate(version, fullVersion, architecture);
    }

    internal void PromoteCandidate(string version, string fullVersion, string architecture)
    {
        lock (Sync)
        {
            try
            {
                if (!UpdateVersion.TryParse(fullVersion, out var running)) return;
                if (UpdateVersion.TryParse(version, out var requested) && !running.CoreEquals(requested)) return;
                if (!CopyVerifiedCore("candidate", "current", running.Display, running.Channel, architecture)) return;
                try { Directory.Delete(Store("candidate"), recursive: true); } catch { }
            }
            catch { }
        }
    }

    internal string? GetRollbackInstaller(string runningVersion,
        UpdateChannel? channel = null, string? architecture = null)
    {
        var found = GetVerified("rollback");
        if (found is null) return null;
        try
        {
            var running = UpdateVersion.Parse(runningVersion);
            var metadata = found.Value.Metadata;
            var rollback = UpdateVersion.Parse(metadata.Version);
            var rollbackChannel = ParseStoredChannel(metadata.Channel);
            var expectedChannel = channel ?? running.Channel;
            if (rollbackChannel != expectedChannel) return null;
            if (expectedChannel == UpdateChannel.Stable && rollback.Channel != UpdateChannel.Stable) return null;
            if (architecture is not null
                && !string.Equals(metadata.Architecture, architecture, StringComparison.OrdinalIgnoreCase)) return null;
            return rollback.CompareForOrdering(running) < 0 ? found.Value.Path : null;
        }
        catch { return null; }
    }

    internal bool TryLaunchRollback(string runningVersion, Action<string> launch) =>
        TryLaunchRollbackCore(runningVersion, null, null, launch);

    internal bool TryLaunchRollback(string runningVersion, UpdateChannel channel, string architecture,
        Action<string> launch) => TryLaunchRollbackCore(runningVersion, channel, architecture, launch);

    private bool TryLaunchRollbackCore(string runningVersion, UpdateChannel? channel, string? architecture,
        Action<string> launch)
    {
        lock (Sync)
        {
            string? path = GetRollbackInstaller(runningVersion, channel, architecture);
            if (path is null) return false;
            launch(path);
            return true;
        }
    }

    private static Entry CreateEntry(string name, long size, string sha256, UpdateVersion version,
        UpdateChannel channel, string architecture) => new()
    {
        Version = version.Display,
        Name = name,
        Size = size,
        Sha256 = sha256.ToLowerInvariant(),
        Channel = ChannelName(channel),
        Architecture = architecture.ToLowerInvariant()
    };

    private static string ChannelName(UpdateChannel channel) =>
        channel == UpdateChannel.Beta ? "beta" : "stable";

    private static UpdateChannel ParseStoredChannel(string? value) =>
        string.Equals(value, "beta", StringComparison.OrdinalIgnoreCase) ? UpdateChannel.Beta : UpdateChannel.Stable;

    private static bool TryValidateEntry(Entry entry, out UpdateVersion version, out UpdateChannel channel,
        out string architecture)
    {
        version = default;
        channel = UpdateChannel.Stable;
        architecture = "";
        if (string.IsNullOrWhiteSpace(entry.Version) || string.IsNullOrEmpty(entry.Name)
            || !string.Equals(Path.GetFileName(entry.Name), entry.Name, StringComparison.Ordinal)
            || !UpdateVersion.TryParse(entry.Version, out version)) return false;
        if (!string.IsNullOrEmpty(entry.Channel))
        {
            if (entry.Channel.Equals("stable", StringComparison.OrdinalIgnoreCase)) channel = UpdateChannel.Stable;
            else if (entry.Channel.Equals("beta", StringComparison.OrdinalIgnoreCase)) channel = UpdateChannel.Beta;
            else return false;
        }
        else channel = version.Channel;
        if (channel != version.Channel) return false;
        if (!string.IsNullOrEmpty(entry.Architecture)) architecture = entry.Architecture.ToLowerInvariant();
        else if (!UpdateFilePolicy.TryGetSetupArchitecture(entry.Name, out architecture)) return false;
        if (!UpdateFilePolicy.IsSupportedArchitecture(architecture)) return false;
        return UpdateFilePolicy.IsValidStoredInstallerName(entry.Name, channel, version, architecture);
    }

    private static bool Verify(string path, Entry entry, UpdateVersion version)
    {
        if (entry.Size <= 0 || entry.Size > UpdateRelease.MaxAssetSize || entry.Sha256 is null
            || entry.Sha256.Length != 64 || !entry.Sha256.All(Uri.IsHexDigit)
            || string.IsNullOrEmpty(entry.Architecture)
            || !UpdateFilePolicy.IsValidStoredInstallerName(entry.Name, version.Channel, version, entry.Architecture)
            || !File.Exists(path) || new FileInfo(path).Length != entry.Size
            || UpdateFilePolicy.IsReparsePointEntry(path)) return false;
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file)).Equals(entry.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}
