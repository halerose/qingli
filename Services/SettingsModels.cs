using System.Text.Json.Serialization;
using PurgeWin.Models;
using PurgeWin.Utilities;

namespace PurgeWin.Services;

public sealed class AppSettings
{
    public string Appearance { get; set; } = "system";
    public string Language { get; set; } = Loc.DefaultLanguage;
    public string SelectedDrive { get; set; } = "ALL";
    public List<string> ExcludedPaths { get; set; } = [];
    public List<string> CustomProjectRoots { get; set; } = [];
    public string ScheduledFrequency { get; set; } = "off";
    public int StaleProjectDays { get; set; } = 0;
    public bool AutoCheckUpdates { get; set; } = true;
    public bool HasCompletedOnboarding { get; set; }
}

public sealed partial class HistoryEntry
{
    public DateTime Date { get; set; }
    public string Trigger { get; set; } = "manual";
    public long FreedBytes { get; set; }
    public int ItemCount { get; set; }
    public bool RecycleBinEmptied { get; set; }
    public bool RecycleBinEmptyRequested { get; set; }
    public List<string> Moved { get; set; } = [];
    public List<string> Skipped { get; set; } = [];
    public List<CleanFailure> Failures { get; set; } = [];
    public bool MayBePartial { get; set; }
    public List<CleanMove> Moves { get; set; } = [];
    public int? SkippedCount { get; set; }
    public int? FailedCount { get; set; }
    public List<CleanRetentionSummary> Retained { get; set; } = [];
    public CleanAction Action { get; set; } = CleanAction.RecycleBin;
    public int DeletedCount { get; set; }
    public long DeletedLogicalBytes { get; set; }
    public long MovedEstimatedBytes { get; set; }
    public List<VolumeSpaceDelta> Volumes { get; set; } = [];
    public bool Cancelled { get; set; }
    public int UnknownCount { get; set; }

    // Old history files stored uncertainty only on individual failures; the
    // persisted flag keeps it after a long failure list is trimmed for storage.
    [JsonIgnore]
    public bool HasPartialUncertainty => MayBePartial || Failures.Any(failure => failure.MayBePartial);
}

public static class HistoryRetention
{
    public const int MaxEntries = 100;
    public const int MaxPathsPerEntry = 50;

    public static void TrimForStorage(HistoryLog log)
    {
        if (log.Entries.Count > MaxEntries)
            log.Entries.RemoveRange(MaxEntries, log.Entries.Count - MaxEntries);
        foreach (var entry in log.Entries) TrimEntry(entry);
    }

    public static void TrimEntry(HistoryEntry entry)
    {
        // Capture overall uncertainty from the complete list before the detail
        // list is truncated, so a MayBePartial item beyond the cap still marks
        // the record after history is reloaded.
        entry.MayBePartial |= entry.Failures.Any(failure => failure.MayBePartial);
        if (entry.Moved.Count > MaxPathsPerEntry)
            entry.Moved.RemoveRange(MaxPathsPerEntry, entry.Moved.Count - MaxPathsPerEntry);
        if (entry.Skipped.Count > MaxPathsPerEntry)
            entry.Skipped.RemoveRange(MaxPathsPerEntry, entry.Skipped.Count - MaxPathsPerEntry);
        if (entry.Failures.Count > MaxPathsPerEntry)
            entry.Failures.RemoveRange(MaxPathsPerEntry, entry.Failures.Count - MaxPathsPerEntry);
        if (entry.Moves.Count > MaxPathsPerEntry)
            entry.Moves.RemoveRange(MaxPathsPerEntry, entry.Moves.Count - MaxPathsPerEntry);
    }
}

public sealed class HistoryLog
{
    public List<HistoryEntry> Entries { get; set; } = [];
}
