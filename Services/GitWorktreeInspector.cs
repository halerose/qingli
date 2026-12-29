using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PurgeWin.Services;

public enum GitWorktreeState { Clean, Dirty, Registered, Unknown }

/// Git's system/global switches do not suppress local files. Even a pinned directory
/// permits creation of missing children. Never give Git a repository path: the only
/// subprocess is the config grammar reader, fed a bounded snapshot over stdin.
public static class GitWorktreeInspector
{
#if PURGE_CONSOLE_TEST
    internal static Action<CancellationToken>? TestInspectMetadata;
    internal static Action<ProcessStartInfo>? TestBeforeConfig;
#endif
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private const int MetadataLimit = 1024 * 1024;

    public static GitWorktreeState Inspect(string directory, CancellationToken token = default)
    {
        if (PathScope.LexicalLocalPath(directory) is not { } localPath) return GitWorktreeState.Unknown;
        directory = localPath;
        var gate = VolumeIoGate.Shared;
        using var local = gate.AcquireRead(gate.ResolveReadRoot(directory), token);
        using var localStop = CancellationTokenSource.CreateLinkedTokenSource(token, local.Token);
        try
        {
            using var pins = new ReadPathPins();
            pins.Open(directory, local.Volume, true);
            string marker = Path.Combine(directory, ".git");
            bool linked = !Directory.Exists(marker);
            SafeFileHandle? markerHandle = null;
            string metadata = marker;
            if (linked)
            {
                markerHandle = pins.Open(marker, local.Volume, false, denyWrite: true)!;
                var line = Utf8.GetString(ReadBytes(markerHandle, MetadataLimit));
                if (!line.StartsWith("gitdir: ", StringComparison.Ordinal)) return GitWorktreeState.Unknown;
                metadata = ResolvePointer(line[8..], directory);
            }
            using var git = gate.AcquireRead(gate.ResolveReadRoot(metadata), localStop.Token);
            using var gitStop = CancellationTokenSource.CreateLinkedTokenSource(localStop.Token, git.Token);
            pins.Open(metadata, git.Volume, true);
            var pointer = ReadText(pins, Path.Combine(metadata, "commondir"), git.Volume);
            string common = pointer is null ? metadata : ResolvePointer(pointer, metadata);
            using var extraLease = pointer is null ? null : gate.AcquireRead(gate.ResolveReadRoot(common), gitStop.Token);
            var commonLease = extraLease ?? git;
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(gitStop.Token, commonLease.Token);
            pins.Open(common, commonLease.Volume, true);
#if PURGE_CONSOLE_TEST
            TestInspectMetadata?.Invoke(stop.Token);
#endif
            stop.Token.ThrowIfCancellationRequested();
            var configs = new List<string>();
            foreach (var (root, volume) in new[] { (metadata, git.Volume), (common, commonLease.Volume) }
                         .DistinctBy(pair => pair.Item1, StringComparer.OrdinalIgnoreCase))
            {
                foreach (string name in new[] { "config", "config.worktree" })
                {
                    var content = ReadText(pins, Path.Combine(root, name), volume);
                    if (content is null) continue;
                    if (!ConfigContentIsLocalOnly(content)) return GitWorktreeState.Unknown;
                    configs.Add(content);
                }
                pins.Open(Path.Combine(root, "info", "exclude"), volume, false, optional: true, denyWrite: true);
                var alternates = ReadText(pins, Path.Combine(root, "objects", "info", "alternates"), volume);
                if (alternates?.Split('\n').Any(line => line.Trim() is { Length: > 0 } value && value[0] != '#') == true)
                    return GitWorktreeState.Unknown;
            }
            bool registered = !linked;
            if (linked)
            {
                string entries = Path.Combine(common, "worktrees");
                if (!string.Equals(Path.GetDirectoryName(metadata), entries, StringComparison.OrdinalIgnoreCase))
                    return GitWorktreeState.Unknown;
                pins.Open(entries, commonLease.Volume, true);
                foreach (var entry in Directory.EnumerateDirectories(entries))
                {
                    stop.Token.ThrowIfCancellationRequested();
                    var back = ReadText(pins, Path.Combine(entry, "gitdir"), commonLease.Volume);
                    if (back is null) return GitWorktreeState.Unknown;
                    string target = ResolvePointer(back, entry);
                    var registeredMarker = pins.Open(target, local.Volume, false, denyWrite: true)!;
                    if (ReadPathPins.SameFile(markerHandle!, registeredMarker)) registered = true;
                }
            }
            foreach (var config in configs.DefaultIfEmpty(""))
                if (!ValidateWithGit(config, stop.Token)) return GitWorktreeState.Unknown;
            stop.Token.ThrowIfCancellationRequested();
            // Avoid an unbounded scan of an unusually large or adversarial tree.
            stop.CancelAfter(TimeSpan.FromSeconds(5));
            var index = pins.Open(Path.Combine(metadata, "index"), git.Volume, false, optional: true, denyWrite: true);
            if (index is null) return registered ? GitWorktreeState.Registered : GitWorktreeState.Unknown;
            var tracked = ParseIndex(ReadBytes(index, 16 * MetadataLimit));
            if (!MatchesFiles(directory, local.Volume, tracked, stop.Token)) return GitWorktreeState.Dirty;
            var head = ReadText(pins, Path.Combine(metadata, "HEAD"), git.Volume)?.Trim();
            if (head is not null && head.StartsWith("ref: refs/heads/", StringComparison.Ordinal))
            {
                string reference = head[5..];
                if (reference.Split('/').Any(part => part is "" or "." or ".." || part.EndsWith('.')
                    || part.EndsWith(' ') || part.IndexOfAny(['\\', ':']) >= 0))
                    return GitWorktreeState.Unknown;
                head = ReadText(pins, Path.Combine(common, reference), commonLease.Volume)?.Trim();
            }
            if (!IsObjectId(head)) return registered ? GitWorktreeState.Registered : GitWorktreeState.Unknown;
            byte[]? commit = ReadObject(common, commonLease.Volume, head!, "commit");
            if (commit is null) return registered ? GitWorktreeState.Registered : GitWorktreeState.Unknown;
            if (commit.Length < 46 || !commit.AsSpan().StartsWith("tree "u8)) return GitWorktreeState.Unknown;
            string tree = Encoding.ASCII.GetString(commit, 5, 40);
            if (!MatchesTree(common, commonLease.Volume, tree, "", tracked, stop.Token) || tracked.Count != 0)
                return GitWorktreeState.Dirty;
            stop.Token.ThrowIfCancellationRequested();
            return registered ? GitWorktreeState.Registered : GitWorktreeState.Clean;
        }
        catch (OperationCanceledException) when (!localStop.IsCancellationRequested) { return GitWorktreeState.Unknown; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or System.ComponentModel.Win32Exception or ArgumentException or InvalidDataException or OverflowException
            or NotSupportedException or TimeoutException)
        {
            return GitWorktreeState.Unknown;
        }
    }

    private static string ResolvePointer(string value, string root)
    {
        value = value.TrimEnd('\r', '\n');
        if (value.Length == 0 || value.IndexOfAny(['\r', '\n', '\0']) >= 0) throw new InvalidDataException();
        // No drive discovery for foreign pointers (including SUBST aliases).
        // A spelling that cannot be verified on this drive stays protected.
        if (PathScope.LexicalLocalPath(value, root) is not { } full
            || !full.StartsWith(root[..3], StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException();
        return full;
    }

    private static string? ReadText(ReadPathPins pins, string path, VolumeIdentity volume)
    {
        var file = pins.Open(path, volume, false, optional: true, denyWrite: true);
        return file is null ? null : Utf8.GetString(ReadBytes(file, MetadataLimit)).TrimStart('\uFEFF');
    }

    private static byte[] ReadBytes(SafeFileHandle file, int limit)
    {
        long length = RandomAccess.GetLength(file);
        if (length > limit) throw new InvalidDataException();
        byte[] data = new byte[length];
        int offset = 0;
        while (offset < data.Length)
        {
            int n = RandomAccess.Read(file, data.AsSpan(offset), offset);
            if (n == 0) throw new EndOfStreamException();
            offset += n;
        }
        return data;
    }

    // Reject unsafe names before launching even the isolated parser. Git performs
    // the authoritative syntax check on the exact same bytes (including quoting,
    // comments, escaped newlines, subsections and inline assignments).
    internal static bool ConfigContentIsLocalOnly(string content)
    {
        if (content.Contains('\0')) return false;
        string section = "";
        bool continuation = false;
        bool inQuotes = false;
        foreach (string raw in content.Split('\n'))
        {
            string line = raw.TrimEnd('\r').TrimStart();
            if (!continuation && line.StartsWith('['))
            {
                int i = 1;
                while (i < line.Length && (char.IsAsciiLetterOrDigit(line[i]) || line[i] is '-' or '.')) i++;
                section = line[1..i].Split('.')[0].ToLowerInvariant();
                if (section is "" or "include" or "includeif" or "filter" or "diff" or "merge") return false;
                bool quoted = false;
                for (; i < line.Length; i++)
                {
                    if (quoted && line[i] == '\\') { i++; continue; }
                    if (line[i] == '"') quoted = !quoted;
                    if (!quoted && line[i] == ']') break;
                }
                if (i >= line.Length) return false;
                line = line[(i + 1)..].TrimStart();
            }
            if (!continuation && line.Length > 0 && line[0] is not (';' or '#'))
            {
                int n = 0;
                while (n < line.Length && (char.IsAsciiLetterOrDigit(line[n]) || line[n] == '-')) n++;
                if (n == 0 || !AllowedKey(section + "." + line[..n])) return false;
            }
            continuation = false;
            for (int i = 0; i < line.Length; i++)
            {
                if (line[i] == '\\') { continuation = ++i == line.Length; continue; }
                if (line[i] == '"') inQuotes = !inQuotes;
                if (!inQuotes && line[i] is ';' or '#') break;
            }
        }
        return true;
    }

    private static bool AllowedKey(string key) => key.ToLowerInvariant() switch
    {
        "core.worktree" or "core.excludesfile" or "core.attributesfile" or "core.hookspath"
            or "core.fsmonitor" or "core.sshcommand" or "core.gitproxy" or "core.editor"
            or "core.pager" or "core.alternaterefscommand" or "core.askpass" => false,
        var k => !k.StartsWith("include.", StringComparison.Ordinal) && !k.StartsWith("includeif.", StringComparison.Ordinal)
            && !k.StartsWith("filter.", StringComparison.Ordinal) && !k.StartsWith("diff.", StringComparison.Ordinal)
            && !k.StartsWith("merge.", StringComparison.Ordinal)
    };

    private static bool ValidateWithGit(string config, CancellationToken token)
    {
        var start = new ProcessStartInfo("git.exe")
        {
            WorkingDirectory = Environment.SystemDirectory, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = Utf8
        };
        foreach (string key in start.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            start.Environment.Remove(key);
        start.Environment["GIT_DIR"] = "NUL";
        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        start.Environment["GIT_CONFIG_GLOBAL"] = "NUL";
        foreach (string arg in new[] { "config", "--no-includes", "--file", "-", "--name-only", "--null", "--list" })
            start.ArgumentList.Add(arg);
#if PURGE_CONSOLE_TEST
        TestBeforeConfig?.Invoke(start);
#endif
        using var process = Process.Start(start);
        if (process is null) return false;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(3));
        try
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            process.StandardInput.WriteAsync(config.AsMemory(), timeout.Token).GetAwaiter().GetResult();
            process.StandardInput.Close();
            process.WaitForExitAsync(timeout.Token).GetAwaiter().GetResult();
            _ = errors.GetAwaiter().GetResult();
            return process.ExitCode == 0 && output.GetAwaiter().GetResult()
                .Split('\0', StringSplitOptions.RemoveEmptyEntries).All(AllowedKey);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return false; }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); process.WaitForExit(5000); }
                catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
        }
    }

    // Only ordinary SHA-1 index v2 entries and loose commit/tree objects can
    // prove a detached copy clean. Unsupported formats fail closed. Never use
    // names from the index/tree as filesystem paths.
    private readonly record struct Entry(uint Mode, string Id);
    private static Dictionary<string, Entry> ParseIndex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 32 || !bytes.StartsWith("DIRC"u8) || BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]) != 2
            || !SHA1.HashData(bytes[..^20]).AsSpan().SequenceEqual(bytes[^20..])) throw new InvalidDataException();
        uint count = BinaryPrimitives.ReadUInt32BigEndian(bytes[8..]);
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        bytes = bytes[12..^20];
        for (uint i = 0; i < count; i++)
        {
            if (bytes.Length < 64 || (bytes[60] & 0xf0) != 0) throw new InvalidDataException();
            int length = bytes[62..].IndexOf((byte)0);
            uint mode = BinaryPrimitives.ReadUInt32BigEndian(bytes[24..]);
            if (length <= 0 || mode is not (0x81a4 or 0x81ed)) throw new InvalidDataException();
            entries.Add(Utf8.GetString(bytes.Slice(62, length)), new(mode, Convert.ToHexString(bytes.Slice(40, 20))));
            bytes = bytes[((62 + length + 8) & ~7)..];
        }
        while (bytes.Length != 0)
        {
            if (bytes.Length < 8 || bytes[0] is < 65 or > 90) throw new InvalidDataException();
            bytes = bytes[checked(8 + (int)BinaryPrimitives.ReadUInt32BigEndian(bytes[4..]))..];
        }
        return entries;
    }

    private static bool MatchesFiles(string root, VolumeIdentity volume, Dictionary<string, Entry> entries,
        CancellationToken token)
    {
        int found = 0;
        var pending = new Stack<string>();
        pending.Push(root);
        var buffer = new byte[65536];
        while (pending.TryPop(out var dir))
        {
            using var folders = new ReadPathPins();
            folders.Open(dir, volume, true);
            foreach (string path in Directory.EnumerateFileSystemEntries(dir))
            {
                token.ThrowIfCancellationRequested();
                string relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (relative == ".git") continue;
                if (Directory.Exists(path)) { pending.Push(path); continue; }
                if (!entries.TryGetValue(relative, out var entry)) return false;
                using var pins = new ReadPathPins();
                var file = pins.Open(path, volume, false, denyWrite: true)!;
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
                hash.AppendData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"blob {RandomAccess.GetLength(file)}\0")));
                long offset = 0;
                int n;
                while ((n = RandomAccess.Read(file, buffer, offset)) > 0)
                {
                    token.ThrowIfCancellationRequested();
                    hash.AppendData(buffer.AsSpan(0, n));
                    offset += n;
                }
                if (Convert.ToHexString(hash.GetHashAndReset()) != entry.Id) return false;
                found++;
            }
        }
        return found == entries.Count;
    }

    private static bool IsObjectId(string? id) => id is { Length: 40 } && id.All(char.IsAsciiHexDigit);

    private static byte[]? ReadObject(string common, VolumeIdentity volume, string id, string type)
    {
        if (!IsObjectId(id)) throw new InvalidDataException();
        id = id.ToLowerInvariant();
        using var pins = new ReadPathPins();
        var file = pins.Open(Path.Combine(common, "objects", id[..2], id[2..]), volume, false, true, true);
        if (file is null) return null;
        using var source = new MemoryStream(ReadBytes(file, MetadataLimit));
        using var inflater = new ZLibStream(source, CompressionMode.Decompress);
        using var data = new MemoryStream();
        byte[] chunk = new byte[8192];
        int n;
        while ((n = inflater.Read(chunk)) != 0)
        {
            if (data.Length + n > 4 * MetadataLimit) throw new InvalidDataException();
            data.Write(chunk, 0, n);
        }
        var bytes = data.ToArray();
        int end = Array.IndexOf(bytes, (byte)0);
        if (end < 0 || !string.Equals(Convert.ToHexString(SHA1.HashData(bytes)), id, StringComparison.OrdinalIgnoreCase)
            || Encoding.ASCII.GetString(bytes, 0, end) != FormattableString.Invariant($"{type} {bytes.Length - end - 1}"))
            throw new InvalidDataException();
        return bytes[(end + 1)..];
    }

    private static bool MatchesTree(string common, VolumeIdentity volume, string id, string prefix,
        Dictionary<string, Entry> entries, CancellationToken token, int depth = 0)
    {
        token.ThrowIfCancellationRequested();
        if (depth > 128) throw new InvalidDataException();
        ReadOnlySpan<byte> data = ReadObject(common, volume, id, "tree") ?? throw new InvalidDataException();
        while (!data.IsEmpty)
        {
            int space = data.IndexOf((byte)' '), end = data.IndexOf((byte)0);
            if (space <= 0 || end <= space || end + 21 > data.Length) throw new InvalidDataException();
            string mode = Encoding.ASCII.GetString(data[..space]);
            string name = Utf8.GetString(data[(space + 1)..end]);
            if (name is "" or "." or ".." || name.IndexOfAny(['/', '\\']) >= 0) throw new InvalidDataException();
            string oid = Convert.ToHexString(data.Slice(end + 1, 20));
            if (mode == "40000")
            {
                if (!MatchesTree(common, volume, oid, prefix + name + "/", entries, token, depth + 1)) return false;
            }
            else if (!entries.Remove(prefix + name, out var entry) || entry.Id != oid
                || mode != (entry.Mode == 0x81a4 ? "100644" : "100755")) return false;
            data = data[(end + 21)..];
        }
        return true;
    }
}
