using System.Collections.Specialized;
using System.ComponentModel;
using PurgeWin.Services;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using PurgeWin.Models;
using PurgeWin.Utilities;

internal static class DevLargeFilesTests
{
    public static void Run(Action<string, bool> check)
    {
        string root = FindRepositoryRoot();
        var originalLanguage = Loc.CurrentLanguage;
        try
        {
            RunLargeFileCategoryChecks(check);
            RunSpecialExplanationChecks(check, root);
            RunDevGroupMappingChecks(check, root);
            RunDevSelectionChecks(check, root);
            RunDevFilteredListChecks(check);
            RunBulkNotificationChecks(check, root);
            RunLargeFileDisplayChecks(check, root);
            RunSegmentContrastChecks(check, root);
        }
        finally
        {
            Loc.SetLanguage(originalLanguage);
        }
    }

    private static void RunLargeFileCategoryChecks(Action<string, bool> check)
    {
        foreach (var language in new[] { "fr", "en", "zh" })
        {
            Loc.SetLanguage(language);
            check($"Large file category names are non-empty in {language}",
                Enum.GetValues<LargeFileCategory>().All(category => !string.IsNullOrWhiteSpace(LargeFileCategoryText.Display(category))));
        }

        Loc.SetLanguage("en");
        var english = Enum.GetValues<LargeFileCategory>().ToDictionary(category => category, LargeFileCategoryText.Display);
        Loc.SetLanguage("zh");
        check("Large file category names have dedicated Chinese translations",
            Enum.GetValues<LargeFileCategory>().All(category => LargeFileCategoryText.Display(category) != english[category]));
        var expectedChinese = new Dictionary<LargeFileCategory, string>
        {
            [LargeFileCategory.All] = "全部",
            [LargeFileCategory.Video] = "视频和录像",
            [LargeFileCategory.Audio] = "音乐和录音",
            [LargeFileCategory.Image] = "照片和图片",
            [LargeFileCategory.Archive] = "压缩包",
            [LargeFileCategory.Document] = "文档和 PDF",
            [LargeFileCategory.DiskImage] = "系统安装镜像",
            [LargeFileCategory.VirtualMachine] = "虚拟机硬盘",
            [LargeFileCategory.AiModel] = "AI 大模型文件",
            [LargeFileCategory.Duplicate] = "重复文件",
            [LargeFileCategory.OneDrive] = "OneDrive 本地文件",
            [LargeFileCategory.Other] = "其他大文件",
        };
        check("Large file categories use the agreed plain Chinese names",
            expectedChinese.All(pair => LargeFileCategoryText.Display(pair.Key) == pair.Value));
    }

    private static void RunSpecialExplanationChecks(Action<string, bool> check, string root)
    {
        var pairs = new List<(string Fr, string En)>();
        string scanner = File.ReadAllText(Path.Combine(root, "Services", "LargeFileScanner.cs"));
        var tuplePattern = new Regex(
            "\\(\\s*\"(?<lf>(?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"(?<le>(?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"(?<ef>(?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*\"(?<ee>(?:[^\"\\\\]|\\\\.)*)\"\\s*\\)",
            RegexOptions.Singleline);
        foreach (Match match in tuplePattern.Matches(scanner))
            pairs.Add((Unescape(match.Groups["ef"].Value), Unescape(match.Groups["ee"].Value)));

        string aiScanner = File.ReadAllText(Path.Combine(root, "Services", "DuplicateAndAiScanner.cs"));
        var assignmentPattern = new Regex(
            "SpecialExplanation\\s*=\\s*\"(?<ef>(?:[^\"\\\\]|\\\\.)*)\"\\s*,\\s*SpecialExplanationEn\\s*=\\s*\"(?<ee>(?:[^\"\\\\]|\\\\.)*)\"",
            RegexOptions.Singleline);
        foreach (Match match in assignmentPattern.Matches(aiScanner))
            pairs.Add((Unescape(match.Groups["ef"].Value), Unescape(match.Groups["ee"].Value)));

        check("Large file special explanations are discovered from scanners", pairs.Count >= 6);
        foreach (var language in new[] { "fr", "en", "zh" })
        {
            Loc.SetLanguage(language);
            check($"Large file special explanations resolve in {language}",
                pairs.All(pair => !string.IsNullOrWhiteSpace(Loc.T(pair.Fr, pair.En))));
        }

        Loc.SetLanguage("zh");
        check("Large file special explanations have dedicated Chinese translations",
            pairs.All(pair => Loc.T(pair.Fr, pair.En) != pair.En && Loc.T(pair.Fr, pair.En) != pair.Fr));
        Loc.SetLanguage("fr");
        check("Large file special explanations keep the French source text",
            pairs.All(pair => Loc.T(pair.Fr, pair.En) == pair.Fr));

        var model = File.ReadAllText(Path.Combine(root, "Models", "LargeFileModels.cs"));
        var view = File.ReadAllText(Path.Combine(root, "Views", "LargeFilesView.xaml"));
        check("Large file items map SpecialExplanation through Loc.T and show it in the row template",
            model.Contains("Loc.T(_specialExplanationFr, SpecialExplanationEn ?? _specialExplanationFr)")
            && model.Contains("OnPropertyChanged(nameof(SpecialExplanation))")
            && view.Contains("x:Bind SpecialExplanation"));
    }

    private static void RunDevGroupMappingChecks(Action<string, bool> check, string root)
    {
        string scanner = File.ReadAllText(Path.Combine(root, "Services", "DevScanner.cs"));
        var globalEntries = DevCatalogRules.GlobalCaches;
        var projectEntries = DevCatalogRules.ProjectArtifacts;
        check("DevScanner groups both shared catalogs by stable identifiers",
            scanner.Contains("Group = DevGroupInfo.ForGlobal(spec.Id)")
            && scanner.Contains("Group = DevGroupInfo.ForProject(rule.Folder)"));
        check("Every global rule has a visible global cache group",
            globalEntries.Length == 15 && globalEntries.All(rule =>
                DevGroupInfo.GlobalCacheGroups.Contains(DevGroupInfo.ForGlobal(rule.Id))));
        check("Every project rule has a visible project group",
            projectEntries.Length == 11 && projectEntries.All(rule =>
                DevGroupInfo.ProjectGroups.Contains(DevGroupInfo.ForProject(rule.Folder))));
        check("Android emulator and AI workspace items carry their on-demand groups",
            Regex.IsMatch(scanner, @"Section\s*=\s*DevSectionKind\.AndroidAvd[\s\S]{0,160}?Group\s*=\s*DevGroup\.AndroidEmulator")
            && Regex.IsMatch(scanner, @"Section\s*=\s*DevSectionKind\.OrphanWorktree[\s\S]{0,160}?Group\s*=\s*DevGroup\.AiWorkspace"));

        var expectedGlobalGroups = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["dev-npm"] = "NodeJs",
            ["dev-pnpm"] = "NodeJs",
            ["dev-yarn"] = "NodeJs",
            ["dev-bun"] = "NodeJs",
            ["dev-nuget-http"] = "DotNetJavaRustGo",
            ["dev-pip"] = "Python",
            ["dev-uv"] = "Python",
            ["dev-gradle"] = "DotNetJavaRustGo",
            ["dev-cargo"] = "DotNetJavaRustGo",
            ["dev-go"] = "DotNetJavaRustGo",
            ["dev-playwright"] = "EditorsAndTestTools",
            ["dev-vscode"] = "EditorsAndTestTools",
            ["dev-cursor"] = "EditorsAndTestTools",
            ["dev-jetbrains"] = "EditorsAndTestTools",
            ["dev-composer"] = "OtherLanguages",
        };
        var expectedProjectGroups = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["node_modules"] = "ProjectFrontendNode",
            [".next"] = "ProjectFrontendNode",
            [".nuxt"] = "ProjectFrontendNode",
            [".svelte-kit"] = "ProjectFrontendNode",
            [".astro"] = "ProjectFrontendNode",
            [".turbo"] = "ProjectFrontendNode",
            ["target"] = "ProjectRust",
            [".venv"] = "ProjectPython",
            ["venv"] = "ProjectPython",
            [".pytest_cache"] = "ProjectPython",
            [".gradle"] = "ProjectJavaKotlin",
        };
        var parsedGlobalRules = globalEntries.Select(rule => (Key: rule.Id, Group: DevGroupInfo.ForGlobal(rule.Id).ToString())).ToList();
        var parsedProjectRules = projectEntries.Select(rule => (Key: rule.Folder, Group: DevGroupInfo.ForProject(rule.Folder).ToString())).ToList();
        check("Global cache rule identifiers match the reviewed set",
            parsedGlobalRules.Select(rule => rule.Key).ToHashSet(StringComparer.Ordinal).SetEquals(expectedGlobalGroups.Keys));
        check("Project artifact rule folders match the reviewed set",
            parsedProjectRules.Select(rule => rule.Key).ToHashSet(StringComparer.Ordinal).SetEquals(expectedProjectGroups.Keys));
        foreach (var (key, expectedGroup) in expectedGlobalGroups)
        {
            var matches = parsedGlobalRules.Where(rule => rule.Key == key).ToList();
            check($"Global cache rule '{key}' maps to DevGroup.{expectedGroup}",
                matches.Count == 1 && matches[0].Group == expectedGroup);
        }
        foreach (var (key, expectedGroup) in expectedProjectGroups)
        {
            var matches = parsedProjectRules.Where(rule => rule.Key == key).ToList();
            check($"Project artifact rule '{key}' maps to DevGroup.{expectedGroup}",
                matches.Count == 1 && matches[0].Group == expectedGroup);
        }
    }

    private static void RunDevSelectionChecks(Action<string, bool> check, string root)
    {
        var globalTab = new[]
        {
            (CanSelect: true, IsSelected: true),
            (CanSelect: true, IsSelected: true),
            (CanSelect: false, IsSelected: false),
        };
        var projectTab = new[]
        {
            (CanSelect: true, IsSelected: false),
            (CanSelect: true, IsSelected: false),
        };
        check("Dev select-all is checked when every selectable visible item of the tab is selected",
            DevTabSelection.SelectAllState(globalTab) == true);
        check("Dev select-all recalculates as unchecked after switching to a tab with nothing selected",
            DevTabSelection.SelectAllState(projectTab) == false);
        check("Dev select-all is indeterminate when only some visible items are selected",
            DevTabSelection.SelectAllState([(CanSelect: true, IsSelected: true), (CanSelect: true, IsSelected: false)]) == null);
        check("Dev select-all stays unchecked when nothing is selectable and ignores protected items",
            DevTabSelection.SelectAllState([(CanSelect: false, IsSelected: false)]) == false
            && DevTabSelection.SelectAllState([]) == false);
        check("Dev select-all never selects protected items",
            !DevTabSelection.ShouldSelect(canSelect: false, selectAll: true)
            && DevTabSelection.ShouldSelect(canSelect: true, selectAll: true)
            && !DevTabSelection.ShouldSelect(canSelect: true, selectAll: false));
        check("Switching back to a tab with selections recalculates select-all as checked again",
            DevTabSelection.SelectAllState(globalTab) == true && DevTabSelection.SelectAllState(projectTab) == false);

        var filter = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+Filter.cs"));
        var cleaning = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+Cleaning.cs"));
        var view = File.ReadAllText(Path.Combine(root, "Views", "DevToolsView.xaml.cs"));
        var xaml = File.ReadAllText(Path.Combine(root, "Views", "DevToolsView.xaml"));
        check("Dev selection summary and clean action only count the current tab's visible items and Safe-mode cleanable bytes",
            filter.Contains("FilteredDevItems.Where(i => i.IsSelected && IsDevSectionComplete(i.Section))")
            && filter.Contains("CleanableDevBytes(item, intent)")
            && cleaning.Contains("var selected = SelectedDevItems.ToList();"));
        check("Dev select-all state recalculates from the visible tab on every selection change",
            filter.Contains("IsAllDevSelected = DevTabSelection.SelectAllState(FilteredDevItems.Select(i => (i.CanSelect, i.IsSelected)))")
            && Regex.IsMatch(filter, @"public void NotifyDevSelection\(\)\s*\{\s*if \(_refreshingRestrictions\) return;\s*UpdateDevSelectAllState\(\);")
            && filter.Contains("_filteredDev.Replace(items.ToList(), GroupsForDevFilter(DevFilter));"));
        var list = XDocument.Parse(xaml).Descendants().Single(node => node.Name.LocalName == "ListView");
        check("Dev headers and items share one virtualizing panel without nested item controls",
            view.Contains("DevListView.ItemsSource = Store.FilteredDevRows;")
            && list.Descendants().Any(node => node.Name.LocalName == "ItemsStackPanel")
            && list.Descendants().Any(node => node.Name.LocalName == "DevRowTemplateSelector")
            && !list.Descendants().Any(node => node.Name.LocalName is "ItemsControl" or "ListView"));
        check("Dev select-all checkbox is three-state and reflects the recalculated store state",
            Regex.IsMatch(xaml, @"x:Name=""SelectAllCheck""[^>]*IsThreeState=""True""")
            && view.Contains("SelectAllCheck.IsChecked = Store.IsAllDevSelected;")
            && view.Contains("Store.SelectAllDev(SelectAllCheck.IsChecked == true);"));
        check("DevToolsView subscribes and unsubscribes named handlers on Loaded and Unloaded",
            Regex.IsMatch(view, @"Loaded \+= OnLoaded;[\s\S]*Unloaded \+= OnUnloaded;")
            && view.Contains("store.PropertyChanged -= OnStorePropertyChanged;")
            && view.Contains("store.FilteredDevItems.CollectionChanged -= OnFilteredDevItemsChanged;")
            && view.Contains("store.FilteredDevRows.CollectionChanged -= OnFilteredDevRowsChanged;")
            && view.Contains("Loc.LanguageChanged -= OnLanguageChanged;")
            && view.Contains("ThemeBrushes.ThemeChanged -= OnThemeChanged;"));
        var largeFilesView = File.ReadAllText(Path.Combine(root, "Views", "LargeFilesView.xaml.cs"));
        check("LargeFilesView shares the same Loaded and Unloaded handler lifecycle",
            Regex.IsMatch(largeFilesView, @"Loaded \+= OnLoaded;[\s\S]*Unloaded \+= OnUnloaded;")
            && largeFilesView.Contains("store.PropertyChanged -= OnStorePropertyChanged;")
            && largeFilesView.Contains("store.FilteredLargeFiles.CollectionChanged -= OnFilteredLargeFilesChanged;")
            && largeFilesView.Contains("Loc.LanguageChanged -= OnLanguageChanged;")
            && largeFilesView.Contains("ThemeBrushes.ThemeChanged -= OnThemeChanged;"));
    }

    private static void RunDevFilteredListChecks(Action<string, bool> check)
    {
        var source = Enumerable.Range(1, 1000).Reverse()
            .Select(n => new FakeDevSelectionItem { Group = DevGroup.ProjectRust, Bytes = n, IsSelected = true })
            .ToList();
        var node = new FakeDevSelectionItem { Group = DevGroup.ProjectFrontendNode, Bytes = 5, IsSelected = true };
        var other = new FakeDevSelectionItem { Bytes = 1, IsSelected = true };
        source.Add(node);
        source.Add(other);

        int summaries = 0;
        bool? all = false;
        long selectedBytes = 0;
        DevFilteredList<FakeDevSelectionItem> visible = null!;
        visible = new(Notify);
        void Notify()
        {
            summaries++;
            all = DevTabSelection.SelectAllState(visible.Items.Select(i => (i.CanSelect, i.IsSelected)));
            selectedBytes = visible.Items.Where(i => i.IsSelected).Sum(i => i.Bytes);
        }
        var selection = new DevSelectionController(Notify);
        selection.Synchronize(source);
        var rowChanges = new List<NotifyCollectionChangedAction>();
        var itemChanges = new List<NotifyCollectionChangedAction>();
        visible.Rows.CollectionChanged += (_, e) => rowChanges.Add(e.Action);
        visible.Items.CollectionChanged += (_, e) => itemChanges.Add(e.Action);

        visible.Replace(source, DevGroupInfo.ProjectGroups);
        check("Dev rows preserve group order, sorted item identities, totals and the fallback group",
            visible.Rows.Count == 1005 && visible.Items.SequenceEqual(source)
            && visible.Rows[0] is DevItemGroup { Key: DevGroup.ProjectFrontendNode, Count: 1, Bytes: 5 }
            && visible.Rows[1] == node
            && visible.Rows[2] is DevItemGroup { Key: DevGroup.ProjectRust, Count: 1000, Bytes: 500500 }
            && visible.Rows.Skip(3).Take(1000).SequenceEqual(source.Take(1000))
            && visible.Rows[^2] is DevItemGroup { Key: DevGroup.Unspecified, Count: 1, Bytes: 1 }
            && visible.Rows[^1] == other);
        check("One dev filter pass resets rows and items once and publishes one selection summary",
            rowChanges is [NotifyCollectionChangedAction.Reset] && itemChanges is [NotifyCollectionChangedAction.Reset]
            && summaries == 1 && all == true && selectedBytes == 500506);

        visible.ClearForScan(source, selection);
        check("Before the first rescan batch there are no dev rows, headers, selected bytes or listeners",
            source.Count == 0 && visible.Rows.Count == 0 && visible.Items.Count == 0 && selection.AttachedCount == 0
            && rowChanges is [NotifyCollectionChangedAction.Reset, NotifyCollectionChangedAction.Reset]
            && itemChanges is [NotifyCollectionChangedAction.Reset, NotifyCollectionChangedAction.Reset]
            && summaries == 2 && all == false && selectedBytes == 0);
        node.IsSelected = false;
        check("Old dev rows cannot notify the store during a rescan", summaries == 2);
    }

    private static void RunBulkNotificationChecks(Action<string, bool> check, string root)
    {
        var filtered = new BulkObservableCollection<FakeLargeFile>();
        var changes = new List<NotifyCollectionChangedAction>();
        filtered.CollectionChanged += (_, e) => changes.Add(e.Action);
        var largeFiles = Enumerable.Range(0, 1000)
            .Select(index => new FakeLargeFile($"file-{index}.bin", (index + 1) * 1024L * 1024L, index % 3 == 0))
            .ToList();
        filtered.ReplaceAll(largeFiles.OrderByDescending(file => file.Bytes));
        check("Filtering 1000 large files replaces the filtered list with one reset notification",
            changes.Count == 1 && changes[0] == NotifyCollectionChangedAction.Reset
            && filtered.Count == 1000 && filtered[0].Bytes == largeFiles.Max(file => file.Bytes));
        filtered.ReplaceAll(largeFiles.Where(file => file.Keep).OrderByDescending(file => file.Bytes));
        check("Re-filtering large files keeps one reset notification per replace",
            changes.Count == 2 && changes[1] == NotifyCollectionChangedAction.Reset
            && filtered.Count == largeFiles.Count(file => file.Keep));

        var devItems = Enumerable.Range(0, 1000)
            .Select(index => new FakeDevSelectionItem { CanSelect = index % 10 != 0 })
            .ToList();
        var notifications = 0;
        var controller = new DevSelectionController(() => notifications++);
        controller.Synchronize(devItems);
        controller.SelectAll(devItems, true);
        check("Selecting all 1000 dev items emits one summary notification",
            notifications == 1 && controller.AttachedCount == 1000
            && devItems.All(item => item.IsSelected == item.CanSelect));
        controller.SelectAll(devItems, false);
        check("Clearing 1000 dev selections emits one summary notification",
            notifications == 2 && devItems.All(item => !item.IsSelected));

        var callbacks = 0;
        var tracked = new FakeDevSelectionItem();
        var single = new DevSelectionController(() => callbacks++);
        single.Attach(tracked);
        single.Attach(tracked);
        single.Synchronize([tracked, tracked]);
        tracked.IsSelected = true;
        check("Repeated attach and replace keep a single selection listener per dev item",
            callbacks == 1 && single.AttachedCount == 1);
        single.Synchronize([]);
        tracked.IsSelected = false;
        check("Replacing dev items detaches removed selection listeners",
            callbacks == 1 && single.AttachedCount == 0);

        var filter = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+Filter.cs"));
        var store = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore.cs"));
        var scanBatch = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+ScanBatch.cs"));
        var largeView = File.ReadAllText(Path.Combine(root, "Views", "LargeFilesView.xaml.cs"));
        check("FilteredLargeFiles uses the bulk replacement collection instead of per-item adds",
            filter.Contains("public BulkObservableCollection<LargeFileItem> FilteredLargeFiles { get; } = [];")
            && filter.Contains("FilteredLargeFiles.ReplaceAll(items.OrderByDescending(i => i.Bytes));")
            && !filter.Contains("FilteredLargeFiles.Clear()")
            && !filter.Contains("FilteredLargeFiles.Add("));
        check("LargeFilesView coalesces store and collection changes into one UI sync",
            largeView.Contains("OnFilteredLargeFilesChanged(object? sender, NotifyCollectionChangedEventArgs e) => RequestSyncUi();")
            && largeView.Contains("OnStorePropertyChanged(object? sender, PropertyChangedEventArgs e) => RequestSyncUi();")
            && largeView.Contains("if (_syncQueued) return;"));
        check("Dev select-all and replacements go through the batched selection controller",
            filter.Contains("_devSelection.SelectAll(FilteredDevItems, select);")
            && filter.Contains("OnPropertyChanged(string.Empty);")
            && scanBatch.Contains("_devSelection.Attach(item)")
            && scanBatch.Contains("_devSelection.Synchronize(merged)")
            && !store.Contains("nameof(DevItem.IsSelected)"));
    }

    private sealed record FakeLargeFile(string Name, long Bytes, bool Keep);

    private sealed class FakeDevSelectionItem : IDevGroupedItem
    {
        public DevGroup Group { get; init; }
        public long Bytes { get; init; }
        private bool _isSelected;

        public bool CanSelect { get; init; } = true;

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value) return;
                _isSelected = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSelected)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
    }

    private static void RunLargeFileDisplayChecks(Action<string, bool> check, string root)
    {
        var originalLanguage = Loc.CurrentLanguage;
        try
        {
            var path = @"C:\Users\me\Downloads";
            var expected = new (string Fr, string En, string Zh)[]
            {
                ("Téléchargements", "Downloads", "下载"),
                ("Bureau", "Desktop", "桌面"),
                ("Documents", "Documents", "文档"),
                ("Vidéos", "Videos", "视频"),
                ("Musique", "Music", "音乐"),
                ("Images", "Pictures", "图片"),
                ("Modèle IA", "AI model", "AI 模型"),
            };
            foreach (var (fr, en, zh) in expected)
            {
                Loc.SetLanguage("zh");
                var label = Loc.T(fr, en);
                check($"Large file folder label '{en}' has a dedicated Chinese translation", label == zh);
                check($"Large file folder display localizes '{en}' before appending the real path",
                    LargeFileDisplay.WithPath(label, path) == $"{zh} ({path})");
                Loc.SetLanguage("en");
                check($"Large file folder display keeps the English label and path for '{en}'",
                    LargeFileDisplay.WithPath(Loc.T(fr, en), path) == $"{en} ({path})");
                Loc.SetLanguage("fr");
                check($"Large file folder display keeps the French label and path for '{fr}'",
                    LargeFileDisplay.WithPath(Loc.T(fr, en), path) == $"{fr} ({path})");
            }
            Loc.SetLanguage("zh");
            check("Large file folder display omits the path when there is none",
                LargeFileDisplay.WithPath("Hugging Face Hub", null) == "Hugging Face Hub"
                && LargeFileDisplay.WithPath("Hugging Face Hub", "") == "Hugging Face Hub");

            var legacyKey = LargeFileDisplay.LegacySpecialLabelEn("Store Ollama");
            check("Legacy cached Store Ollama label maps to its English catalog key", legacyKey == "Ollama store");
            check("Legacy cached Store Ollama entry shows its Chinese name without rescanning",
                Loc.T("Store Ollama", legacyKey ?? "Store Ollama") == "Ollama 模型库");
            check("Legacy Store Ollama explanation keeps its Chinese translation",
                Loc.T("Poids de modèles téléchargés par Ollama.", "Model weights downloaded by Ollama.") == "Ollama 下载的模型权重。");
            var restored = LargeFileDisplay.RestoreFolderDisplay(
                "Téléchargements (C:\\Users\\me\\Downloads)", "Downloads (C:\\Users\\me\\Downloads)", null);
            check("Legacy cached folder display splits its label and path",
                restored.LabelFr == "Téléchargements" && restored.LabelEn == "Downloads"
                && restored.Path == @"C:\Users\me\Downloads");
            check("Legacy cached folder display localizes the label and keeps the path",
                LargeFileDisplay.WithPath(Loc.T(restored.LabelFr, restored.LabelEn ?? restored.LabelFr), restored.Path)
                    == @"下载 (C:\Users\me\Downloads)");
            var restoredNew = LargeFileDisplay.RestoreFolderDisplay("Téléchargements", "Downloads", @"C:\Users\me\Downloads");
            check("Restored folder display keeps separately stored labels and paths intact",
                restoredNew.LabelFr == "Téléchargements" && restoredNew.LabelEn == "Downloads"
                && restoredNew.Path == @"C:\Users\me\Downloads");

            var scanner = File.ReadAllText(Path.Combine(root, "Services", "LargeFileScanner.cs"));
            var aiScanner = File.ReadAllText(Path.Combine(root, "Services", "DuplicateAndAiScanner.cs"));
            var model = File.ReadAllText(Path.Combine(root, "Models", "LargeFileModels.cs"));
            var cache = File.ReadAllText(Path.Combine(root, "ViewModels", "PurgeStore+ScopeCache.cs"));
            check("Large file scanner passes folder labels and path separately instead of concatenating them before Loc.T",
                scanner.Contains("FolderDisplay = rootLabelFr,")
                && scanner.Contains("FolderDisplayEn = rootLabelEn,")
                && scanner.Contains("FolderPath = Path.GetDirectoryName(file.FullName),")
                && !scanner.Contains("FolderDisplay = $\"{rootLabelFr}"));
            check("AI model scanner stores its folder label and store path separately",
                aiScanner.Contains("FolderDisplay = \"Modèle IA\",")
                && aiScanner.Contains("FolderDisplayEn = \"AI model\", FolderPath = Path.GetFileName(store),"));
            check("Large file model localizes the label before appending FolderPath",
                model.Contains("LargeFileDisplay.WithPath(Loc.T(_folderFr, FolderDisplayEn ?? _folderFr), FolderPath)")
                && model.Contains("public string? FolderPath { get; init; }"));
            check("Large file model and cache restore apply the legacy Store Ollama fallback",
                model.Contains("LargeFileDisplay.LegacySpecialLabelEn(_specialLabelFr)")
                && cache.Contains("LargeFileDisplay.LegacySpecialLabelEn(d.SpecialLabel)")
                && cache.Contains("LargeFileDisplay.RestoreFolderDisplay(d.FolderDisplay, d.FolderDisplayEn, d.FolderPath)")
                && cache.Contains("string? FolderPath = null);"));
            string largeFilesXaml = File.ReadAllText(Path.Combine(root, "Views", "LargeFilesView.xaml"));
        string largeFilesCode = File.ReadAllText(Path.Combine(root, "Views", "LargeFilesView.xaml.cs"));
        string largeFileModels = File.ReadAllText(Path.Combine(root, "Models", "LargeFileModels.cs"));
        check("Large Files renders one white card with row dividers, header-aligned actions and extension glyphs",
            largeFilesXaml.Contains("x:Name=\"HeaderActionsPanel\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("x:Name=\"ScopeBar\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("Height=\"32\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("ColumnSpacing=\"8\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("BorderThickness=\"0,1,0,0\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("Padding=\"24,12,24,24\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("x:Name=\"FilesCard\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("RowDivider", StringComparison.Ordinal)
            && !largeFilesXaml.Contains("CardBorderSoft", StringComparison.Ordinal)
            && !largeFilesXaml.Contains("BorderThickness=\"1\" CornerRadius=\"12\" Padding=\"4\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("Setter Property=\"Padding\" Value=\"0\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("ScrollViewer.VerticalScrollBarVisibility=\"Visible\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("<Style TargetType=\"ScrollBar\" BasedOn=\"{StaticResource DefaultScrollBarStyle}\">", StringComparison.Ordinal)
            && largeFilesXaml.Contains("<Setter Property=\"Margin\" Value=\"0,4,3,4\"/>", StringComparison.Ordinal)
            && largeFilesXaml.Contains("<Setter Property=\"IndicatorMode\" Value=\"MouseIndicator\"/>", StringComparison.Ordinal)
            && largeFilesXaml.Contains("x:Name=\"ScanBtn\" Content=\"Analyser\" Role=\"Ink\" Height=\"32\" CornerRadius=\"8\" Click=\"OnScanClick\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("x:Name=\"ModeCombo\" Height=\"32\" MinWidth=\"156\" Padding=\"10,0\" CornerRadius=\"8\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("x:Name=\"CleanSelectedBtn\" Content=\"Envoyer à la Corbeille\" Variant=\"Primary\" Height=\"32\" CornerRadius=\"8\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("<Run Text=\"{x:Bind FolderLabel, Mode=OneWay}\" Foreground=\"{ThemeResource InfoIconInk}\"/>", StringComparison.Ordinal)
            && largeFilesXaml.Contains("<Run Text=\"{x:Bind ModifiedLabel, Mode=OneWay}\"/>", StringComparison.Ordinal)
            && Regex.Matches(largeFilesXaml, "Width=\"112\"").Count >= 3
            && largeFilesXaml.Contains("Role=\"Ink\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("FontGlyphVisibility", StringComparison.Ordinal)
            && largeFilesXaml.Contains("DatabaseGlyphVisibility", StringComparison.Ordinal)
            && largeFilesCode.Contains("HeaderActions => HeaderActionsPanel", StringComparison.Ordinal)
            && largeFilesCode.Contains("FilesCard.Visibility", StringComparison.Ordinal)
            && largeFilesCode.Contains("永久删除所选", StringComparison.Ordinal)
            && largeFileModels.Contains("public string ModifiedLabel => RelativeDate.Format(LastModified);", StringComparison.Ordinal)
            && largeFileModels.Contains("public string Subtitle => $\"{FolderLabel} · {ModifiedLabel}\";", StringComparison.Ordinal)
            && !largeFileModels.Contains(" · modified ", StringComparison.Ordinal)
            && !largeFileModels.Contains(" · modifié ", StringComparison.Ordinal)
            && !largeFileModels.Contains("}修改", StringComparison.Ordinal));
        string driveScopeXaml = File.ReadAllText(Path.Combine(root, "Controls", "DriveScopeBar.xaml"));
        string driveScopeCode = File.ReadAllText(Path.Combine(root, "Controls", "DriveScopeBar.xaml.cs"));
        check("Drive scope bar removes the trailing inline gap when the status tail is hidden",
            driveScopeXaml.Contains("x:Name=\"ScopeTail\"", StringComparison.Ordinal)
            && driveScopeXaml.Contains("Visibility=\"Collapsed\"", StringComparison.Ordinal)
            && driveScopeCode.Contains("ScopeTail.Visibility = ScopeStatus.Visibility == Visibility.Visible || ScanRing.Visibility == Visibility.Visible", StringComparison.Ordinal));
        check("Large file rows pick extension-aware line icons instead of one generic page glyph",
            largeFileModels.Contains("LargeFileTypeIcons", StringComparison.Ordinal)
            && largeFileModels.Contains("\".exe\"", StringComparison.Ordinal)
            && largeFileModels.Contains("\".msi\"", StringComparison.Ordinal)
            && largeFileModels.Contains("\".apk\"", StringComparison.Ordinal)
            && largeFileModels.Contains("\".sql\"", StringComparison.Ordinal)
            && largeFileModels.Contains("\".db\"", StringComparison.Ordinal)
            && largeFileModels.Contains("\"\\uE7B8\"", StringComparison.Ordinal)
            && largeFileModels.Contains("\"\\uE8EA\"", StringComparison.Ordinal)
            && largeFileModels.Contains("\"\\uE756\"", StringComparison.Ordinal)
            && largeFileModels.Contains("\"\\uE958\"", StringComparison.Ordinal)
            && largeFilesXaml.Contains("M 2.5,4 C 2.5,2.4 5,1.4 8,1.4", StringComparison.Ordinal));
        check("Large file scanning leaves duplicate detection to the on-demand check",
                !scanner.Contains("MarkDuplicates")
                && aiScanner.Contains("DuplicateCheck.FindDuplicates")
                && cache.Contains("ClearDuplicateMarkers(LargeFileItems)")
                && cache.Contains("DuplicateStatus = DuplicateCheckStatus.NotChecked"));
        }
        finally
        {
            Loc.SetLanguage(originalLanguage);
        }
    }

    private static void RunSegmentContrastChecks(Action<string, bool> check, string root)
    {
        var document = XDocument.Load(Path.Combine(root, "Theme", "ButtonHover.xaml"));
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var template = document.Descendants().SingleOrDefault(e => e.Name.LocalName == "ControlTemplate"
            && (string?)e.Attribute(x + "Key") == "LiquidSegmentButtonTemplate");
        check("Liquid segment buttons use a dedicated template for pointer states", template is not null);
        if (template is not null)
        {
            foreach (var stateName in new[] { "Normal", "PointerOver", "Pressed" })
            {
                var state = template.Descendants().FirstOrDefault(e => e.Name.LocalName == "VisualState"
                    && (string?)e.Attribute(x + "Name") == stateName);
                check($"Liquid segment {stateName} state keeps label text at full opacity",
                    state is not null && !state.Descendants().Any(d => d.Name.LocalName == "Setter"));
            }
        }
        var style = document.Descendants().SingleOrDefault(e => e.Name.LocalName == "Style"
            && (string?)e.Attribute(x + "Key") == "LiquidSegmentButton");
        check("LiquidSegmentButton style applies the full-opacity template",
            style is not null && style.Descendants().Any(e => e.Name.LocalName == "Setter"
                && (string?)e.Attribute("Property") == "Template"
                && ((string?)e.Attribute("Value"))?.Contains("LiquidSegmentButtonTemplate") == true));
    }

    private static string Unescape(string value) =>
        value.Replace("\\\"", "\"").Replace("\\\\", "\\");

    private static string FindRepositoryRoot()
    {
        foreach (string start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
        {
            var directory = new DirectoryInfo(start);
            while (directory is not null)
            {
                if (File.Exists(Path.Combine(directory.FullName, "PurgeWin.csproj"))
                    && File.Exists(Path.Combine(directory.FullName, "Utilities", "Strings.zh-Hans.json")))
                    return directory.FullName;
                directory = directory.Parent;
            }
        }
        throw new DirectoryNotFoundException("Could not locate the repository root for Dev/LargeFiles checks.");
    }
}
