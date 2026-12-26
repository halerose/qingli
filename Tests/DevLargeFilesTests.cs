using System.Text;
using System.Text.RegularExpressions;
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
        var devModels = File.ReadAllText(Path.Combine(root, "Models", "DevModels.cs"));
        var enumMatch = Regex.Match(devModels, @"public\s+enum\s+DevGroup\s*\{(?<body>[^}]*)\}", RegexOptions.Singleline);
        var enumMembers = enumMatch.Success
            ? enumMatch.Groups["body"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(token => Regex.Match(token, @"^\w+").Value).Where(name => name.Length > 0).ToHashSet(StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        check("DevGroup enumeration defines its members", enumMembers.Count >= 11);

        string scanner = File.ReadAllText(Path.Combine(root, "Services", "DevScanner.cs"));
        var globalEntries = ExtractEntryStrings(scanner, "GlobalSpecs =");
        var projectEntries = ExtractEntryStrings(scanner, "ProjectRules =");
        var globalGroups = new HashSet<string>(StringComparer.Ordinal)
        {
            "NodeJs", "Python", "DotNetJavaRustGo", "OtherLanguages", "EditorsAndTestTools"
        };
        var projectGroups = new HashSet<string>(StringComparer.Ordinal)
        {
            "ProjectFrontendNode", "ProjectPython", "ProjectRust", "ProjectJavaKotlin"
        };

        var globalInvalid = globalEntries.Where(entry => !HasValidGroup(entry, enumMembers, globalGroups)).ToList();
        var projectInvalid = projectEntries.Where(entry => !HasValidGroup(entry, enumMembers, projectGroups)).ToList();
        check($"DevScanner defines all global cache rules (found {globalEntries.Count})", globalEntries.Count == 15);
        check($"Every global cache rule maps to a valid DevGroup (invalid {globalInvalid.Count})",
            globalEntries.Count > 0 && globalInvalid.Count == 0);
        check($"DevScanner defines all project artifact rules (found {projectEntries.Count})", projectEntries.Count == 11);
        check($"Every project artifact rule maps to a valid DevGroup (invalid {projectInvalid.Count})",
            projectEntries.Count > 0 && projectInvalid.Count == 0);
        check("Android emulator and AI workspace items carry their on-demand groups",
            Regex.IsMatch(scanner, @"Section\s*=\s*DevSectionKind\.AndroidAvd[\s\S]{0,160}?Group\s*=\s*DevGroup\.AndroidEmulator")
            && Regex.IsMatch(scanner, @"Section\s*=\s*DevSectionKind\.OrphanWorktree[\s\S]{0,160}?Group\s*=\s*DevGroup\.AiWorkspace"));
    }

    private static bool HasValidGroup(string entry, HashSet<string> enumMembers, HashSet<string> allowedGroups)
    {
        var matches = Regex.Matches(entry, @"DevGroup\.(\w+)");
        if (matches.Count != 1) return false;
        var name = matches[0].Groups[1].Value;
        return enumMembers.Contains(name) && allowedGroups.Contains(name);
    }

    private static List<string> ExtractEntryStrings(string source, string declaration)
    {
        var entries = new List<string>();
        int declarationIndex = source.IndexOf(declaration, StringComparison.Ordinal);
        if (declarationIndex < 0) return entries;
        int open = source.IndexOf('[', declarationIndex);
        if (open < 0) return entries;
        int index = open + 1;
        while (index < source.Length)
        {
            int next = source.IndexOf("new(", index, StringComparison.Ordinal);
            if (next < 0) break;
            // Stop when the declaration array has already closed before this entry.
            int closeArray = FindArrayClose(source, open);
            if (closeArray >= 0 && next > closeArray) break;
            int cursor = next + 4;
            int depth = 1;
            var builder = new StringBuilder();
            while (cursor < source.Length)
            {
                char current = source[cursor];
                if (current == '"')
                {
                    builder.Append(current);
                    cursor++;
                    while (cursor < source.Length)
                    {
                        char inner = source[cursor++];
                        builder.Append(inner);
                        if (inner == '\\' && cursor < source.Length)
                        {
                            builder.Append(source[cursor++]);
                            continue;
                        }
                        if (inner == '"') break;
                    }
                    continue;
                }
                if (current == '(') depth++;
                else if (current == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        cursor++;
                        break;
                    }
                }
                builder.Append(current);
                cursor++;
            }
            entries.Add(builder.ToString());
            index = cursor;
        }
        return entries;
    }

    private static int FindArrayClose(string source, int open)
    {
        int depth = 0;
        bool inString = false;
        for (int i = open; i < source.Length; i++)
        {
            char current = source[i];
            if (inString)
            {
                if (current == '\\') { i++; continue; }
                if (current == '"') inString = false;
                continue;
            }
            if (current == '"') { inString = true; continue; }
            if (current == '[') depth++;
            else if (current == ']' && --depth == 0) return i;
        }
        return -1;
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
