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
}

public sealed class HistoryLog
{
    public List<HistoryEntry> Entries { get; set; } = [];
}
