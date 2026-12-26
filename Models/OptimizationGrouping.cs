namespace PurgeWin.Models;

public enum OptimizationSubTab { StartupApps, Maintenance }

public enum StartupSourceKind
{
    CurrentUserRun,
    LocalMachineRun,
    LocalMachineRun32,
    UserStartupFolder,
    CommonStartupFolder,
    PackagedTask,
}

public enum StartupSourceGroup
{
    CurrentUser,
    SystemAllUsers,
    PackagedApps,
}

public static class StartupSourceGrouping
{
    public static IReadOnlyList<StartupSourceGroup> OrderedGroups { get; } =
    [
        StartupSourceGroup.CurrentUser,
        StartupSourceGroup.SystemAllUsers,
        StartupSourceGroup.PackagedApps,
    ];

    public static StartupSourceGroup GroupFor(StartupSourceKind kind) => kind switch
    {
        StartupSourceKind.CurrentUserRun or StartupSourceKind.UserStartupFolder => StartupSourceGroup.CurrentUser,
        StartupSourceKind.LocalMachineRun or StartupSourceKind.LocalMachineRun32 or StartupSourceKind.CommonStartupFolder => StartupSourceGroup.SystemAllUsers,
        StartupSourceKind.PackagedTask => StartupSourceGroup.PackagedApps,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown startup source kind."),
    };

    public static bool RequiresAdminNote(StartupSourceGroup group) => group == StartupSourceGroup.SystemAllUsers;
}
