using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.UI.Xaml;
using PurgeWin.Models;
using PurgeWin.Utilities;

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

public sealed class AppSettings
{
    /// "system", "light" or "dark" (AppearanceMode).
    public string Appearance { get; set; } = "system";
    /// "fr", "en" or "zh".
    public string Language { get; set; } = Loc.DefaultLanguage;
    /// "ALL" or a drive root like "C:\\", "D:\\", "E:\\".
    public string SelectedDrive { get; set; } = DriveVolumeItem.AllDrivesKey;
    public List<string> ExcludedPaths { get; set; } = [];
    public List<string> CustomProjectRoots { get; set; } = [];
    /// "off", "weekly", "monthly", "quarterly"
    public string ScheduledFrequency { get; set; } = "off";
    /// Minimum days untouched for project build folders (0 = all, 30, 90, 180, 365).
    public int StaleProjectDays { get; set; } = 0;
    public bool AutoCheckUpdates { get; set; } = true;
    public bool EmptyRecycleBinAfterCleaning { get; set; }
    public bool HasCompletedOnboarding { get; set; }
}

/// Port of CleanupHistoryEntry.
public sealed class HistoryEntry
{
    public DateTime Date { get; set; }
    public string Trigger { get; set; } = "manual"; // manual | safe | scheduled
    public long FreedBytes { get; set; }
    public int ItemCount { get; set; }
    public bool RecycleBinEmptied { get; set; }
    public bool RecycleBinEmptyRequested { get; set; }
    public List<string> Moved { get; set; } = [];
    public List<string> Skipped { get; set; } = [];
    public List<CleanFailure> Failures { get; set; } = [];
    public List<CleanMove> Moves { get; set; } = [];
    public int? SkippedCount { get; set; }
    public int? FailedCount { get; set; }
    public List<CleanRetentionSummary> Retained { get; set; } = [];

    [JsonIgnore]
    public Visibility FailureDetailsVisibility => Failures.Count > 0 || Skipped.Count > 0 ? Visibility.Visible : Visibility.Collapsed;

    [JsonIgnore]
    public string FailureDetailsLabel => Loc.T("Voir les éléments non nettoyés", "View items not cleaned", "查看未清理项");

    [JsonIgnore]
    public string FailureDetailsText => string.Join("\n", Failures.Count > 0 ? Failures.Select(CleanResultText.Detail) : Skipped);

    [JsonIgnore]
    public string DateText => Date.ToString(Loc.CurrentLanguage switch
    {
        "zh" => "yyyy年M月d日 HH:mm",
        "en" => "MMM d, yyyy HH:mm",
        _ => "dd/MM/yyyy HH:mm"
    }, Loc.FormattingCulture);

    [JsonIgnore]
    public string FreedText => "≈ " + ByteFormatter.Format(FreedBytes);

    [JsonIgnore]
    public string SummaryText
    {
        get
        {
            var mode = Trigger switch
            {
                "safe" => Loc.T("Nettoyage rapide sécurisé", "Quick safe clean"),
                "scheduled" => Loc.T("Nettoyage planifié", "Scheduled clean"),
                "uninstall" => Loc.T("Désinstallation & nettoyage", "Uninstall & clean"),
                "optimization" => Loc.T("Maintenance système", "System Maintenance"),
                _ => Loc.T("Nettoyage manuel", "Manual clean")
            };
            if (Trigger == "optimization") return Loc.T($"{ItemCount} tâche(s) de maintenance · {mode}",
                $"{ItemCount} maintenance task(s) · {mode}", $"{ItemCount} 项维护任务 · {mode}");
            string count = Trigger == "uninstall"
                ? Loc.T($"{ItemCount} élément(s) traité(s)", $"{ItemCount} item(s) processed", $"已处理 {ItemCount} 项")
                : Loc.T($"{ItemCount} élément(s) déplacé(s) vers la Corbeille", $"{ItemCount} item(s) moved to Recycle Bin", $"{ItemCount} 项已移入回收站");
            string status = RecycleBinEmptied ? Loc.T(" · Corbeille vidée", " · Recycle Bin emptied", " · 回收站已清空")
                : RecycleBinEmptyRequested ? Loc.T(" · Corbeille non entièrement vidée", " · Recycle Bin not completely emptied", " · 回收站未能完全清空") : "";
            return $"{count}{status} · {mode}";
        }
    }
}

public sealed class HistoryLog
{
    public List<HistoryEntry> Entries { get; set; } = [];
}
