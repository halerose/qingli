#if !PURGE_CONSOLE_TEST
using Microsoft.UI.Xaml;
#endif
using PurgeWin.Utilities;

namespace PurgeWin.Models;

public enum DevGroup
{
    Unspecified,
    NodeJs,
    Python,
    DotNetJavaRustGo,
    OtherLanguages,
    EditorsAndTestTools,
    ProjectFrontendNode,
    ProjectPython,
    ProjectRust,
    ProjectJavaKotlin,
    AndroidEmulator,
    AiWorkspace,
}

public static class DevGroupInfo
{
    public static IReadOnlyList<DevGroup> GlobalCacheGroups { get; } =
        [DevGroup.NodeJs, DevGroup.Python, DevGroup.DotNetJavaRustGo, DevGroup.OtherLanguages, DevGroup.EditorsAndTestTools];

    public static IReadOnlyList<DevGroup> ProjectGroups { get; } =
        [DevGroup.ProjectFrontendNode, DevGroup.ProjectPython, DevGroup.ProjectRust, DevGroup.ProjectJavaKotlin];

    public static IReadOnlyList<DevGroup> OnDemandGroups { get; } =
        [DevGroup.AndroidEmulator, DevGroup.AiWorkspace];

    public static IReadOnlyList<DevGroup> AllGroups { get; } =
        [.. GlobalCacheGroups, .. ProjectGroups, .. OnDemandGroups];

    public static DevGroup ForGlobal(string id) => id switch
    {
        "dev-npm" or "dev-pnpm" or "dev-yarn" or "dev-bun" => DevGroup.NodeJs,
        "dev-nuget-http" or "dev-gradle" or "dev-cargo" or "dev-go" => DevGroup.DotNetJavaRustGo,
        "dev-pip" or "dev-uv" => DevGroup.Python,
        "dev-playwright" or "dev-vscode" or "dev-cursor" or "dev-jetbrains" => DevGroup.EditorsAndTestTools,
        "dev-composer" => DevGroup.OtherLanguages,
        _ => DevGroup.Unspecified,
    };

    public static DevGroup ForProject(string folder) => folder switch
    {
        "node_modules" or ".next" or ".nuxt" or ".svelte-kit" or ".astro" or ".turbo" => DevGroup.ProjectFrontendNode,
        "target" => DevGroup.ProjectRust,
        ".venv" or "venv" or ".pytest_cache" => DevGroup.ProjectPython,
        ".gradle" => DevGroup.ProjectJavaKotlin,
        _ => DevGroup.Unspecified,
    };

    public static string Title(DevGroup group) => group switch
    {
        DevGroup.NodeJs => Loc.T("JS / Node", "JS / Node"),
        DevGroup.Python => Loc.T("Python", "Python"),
        DevGroup.DotNetJavaRustGo => Loc.T(".NET / Java / Rust / Go", ".NET / Java / Rust / Go"),
        DevGroup.OtherLanguages => Loc.T("Autres langages", "Other languages"),
        DevGroup.EditorsAndTestTools => Loc.T("Éditeurs et outils de test", "Editors & test tools"),
        DevGroup.ProjectFrontendNode => Loc.T("Frontend / Node", "Frontend / Node"),
        DevGroup.ProjectPython => Loc.T("Python", "Python"),
        DevGroup.ProjectRust => Loc.T("Rust", "Rust"),
        DevGroup.ProjectJavaKotlin => Loc.T("Java / Kotlin", "Java / Kotlin"),
        DevGroup.AndroidEmulator => Loc.T("Émulateurs Android", "Android Emulators"),
        DevGroup.AiWorkspace => Loc.T("Espaces de travail IA", "AI workspaces"),
        _ => Loc.T("Autre", "Other"),
    };

    public static string Description(DevGroup group) => group switch
    {
        DevGroup.NodeJs => "npm · pnpm · Yarn · Bun",
        DevGroup.Python => "pip · uv",
        DevGroup.DotNetJavaRustGo => "NuGet · Gradle · Cargo · Go",
        DevGroup.OtherLanguages => "Composer",
        DevGroup.EditorsAndTestTools => "VS Code · Cursor · JetBrains · Playwright",
        DevGroup.ProjectFrontendNode => "node_modules · Next.js · Nuxt · SvelteKit · Astro · Turbo",
        DevGroup.ProjectPython => ".venv · venv · pytest",
        DevGroup.ProjectRust => "Cargo target",
        DevGroup.ProjectJavaKotlin => "Gradle",
        DevGroup.AndroidEmulator => "AVD",
        DevGroup.AiWorkspace => "Claude · Codex · Cursor",
        _ => "",
    };
}

public interface IDevGroupedItem : IDevSelectableItem
{
    DevGroup Group { get; }
    long Bytes { get; }
}

public sealed record DevItemGroup(DevGroup Key, int Count, long Bytes)
{
    public bool ShowColumnLabels { get; init; }
    public string Title => DevGroupInfo.Title(Key);
    public string Description => DevGroupInfo.Description(Key);
    public string SummaryText => Loc.Format(
        $"{Count} éléments · {ByteFormatter.Format(Bytes)}",
        $"{Count} items · {ByteFormatter.Format(Bytes)}");
    public string CapacityColumnLabel => Loc.T("Capacité", "Size", "容量");
    public string ActionsColumnLabel => Loc.T("Actions", "Actions", "操作");
#if !PURGE_CONSOLE_TEST
    public Visibility ColumnLabelsVisibility => ShowColumnLabels ? Visibility.Visible : Visibility.Collapsed;
#endif
}

// The ListView virtualizes each header and item independently. Selection only sees items.
internal sealed class DevFilteredList<T>(Action notifySelection) where T : class, IDevGroupedItem
{
    public BulkObservableCollection<T> Items { get; } = [];
    public BulkObservableCollection<object> Rows { get; } = [];

    public void Replace(IReadOnlyList<T> sorted, IReadOnlyList<DevGroup> order)
    {
        var groups = sorted.ToLookup(item => item.Group);
        var rows = new List<object>(sorted.Count + groups.Count);
        bool firstGroup = true;
        foreach (var key in order.Append(DevGroup.Unspecified))
        {
            var members = groups[key];
            if (!members.Any()) continue;
            rows.Add(new DevItemGroup(key, members.Count(), members.Sum(item => item.Bytes))
            {
                ShowColumnLabels = firstGroup
            });
            firstGroup = false;
            rows.AddRange(members);
        }
        Items.ReplaceAll(sorted);
        Rows.ReplaceAll(rows);
        notifySelection();
    }

    public void ClearForScan(ICollection<T> source, DevSelectionController selection)
    {
        selection.Clear();
        source.Clear();
        Items.Clear();
        Rows.Clear();
        notifySelection();
    }
}
