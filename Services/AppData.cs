using System.Text.Json;

namespace PurgeWin.Services;

/// Port of AppSupportFolder: everything Purge keeps lives in
/// %LOCALAPPDATA%\Purge. Nothing is uploaded.
public static class AppData
{
    public static string Folder
    {
        get
        {
#if PURGE_UX_TEST
            var testRoot = Environment.GetEnvironmentVariable("PURGE_TEST_DATA_ROOT");
            if (!string.IsNullOrWhiteSpace(testRoot) && Path.IsPathFullyQualified(testRoot))
            {
                Directory.CreateDirectory(testRoot!);
                return testRoot!;
            }
#endif
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Purge");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static readonly object IoLock = new();
    private const int MaxHistoryEntries = 100;
    private const int MaxPathsPerHistoryEntry = 50;
#if PURGE_UX_TEST
    internal static Action<string, long>? TestSaveObserver { get; set; }
#endif

    public static T Load<T>(string name) where T : new()
    {
        lock (IoLock)
        {
            try
            {
                var path = Path.Combine(Folder, name);
                return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) ?? new T() : new T();
            }
            catch { return new T(); }
        }
    }

    public static void Save<T>(string name, T value)
    {
#if PURGE_UX_TEST
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
#endif
        lock (IoLock)
        {
            var tmp = Path.Combine(Folder, $"{name}.tmp-{Guid.NewGuid():N}");
            try
            {
                if (value is HistoryLog log)
                {
                    if (log.Entries.Count > MaxHistoryEntries)
                        log.Entries.RemoveRange(MaxHistoryEntries, log.Entries.Count - MaxHistoryEntries);
                    foreach (var entry in log.Entries)
                    {
                        if (entry.Moved.Count > MaxPathsPerHistoryEntry)
                            entry.Moved.RemoveRange(MaxPathsPerHistoryEntry, entry.Moved.Count - MaxPathsPerHistoryEntry);
                        if (entry.Skipped.Count > MaxPathsPerHistoryEntry)
                            entry.Skipped.RemoveRange(MaxPathsPerHistoryEntry, entry.Skipped.Count - MaxPathsPerHistoryEntry);
                        if (entry.Failures.Count > MaxPathsPerHistoryEntry)
                            entry.Failures.RemoveRange(MaxPathsPerHistoryEntry, entry.Failures.Count - MaxPathsPerHistoryEntry);
                        if (entry.Moves.Count > MaxPathsPerHistoryEntry)
                            entry.Moves.RemoveRange(MaxPathsPerHistoryEntry, entry.Moves.Count - MaxPathsPerHistoryEntry);
                    }
                }
                var path = Path.Combine(Folder, name);
                File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
                File.Move(tmp, path, overwrite: true);
            }
            catch { /* ignore disk full or lock */ }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
#if PURGE_UX_TEST
                TestSaveObserver?.Invoke(name, System.Diagnostics.Stopwatch.GetTimestamp() - started);
#endif
            }
        }
    }
}
