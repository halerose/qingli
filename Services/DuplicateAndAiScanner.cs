using PurgeWin.Models;

namespace PurgeWin.Services;

/// Purge for Windows:
/// 1) Scans local AI model stores (Ollama, Hugging Face Hub, LM Studio, GPT4All, Jan)
/// 2) Groups byte-identical files (size -> first/last 16 KB -> SHA-256) and suggests a keeper.
public static class DuplicateAndAiScanner
{
    public static List<LargeFileItem> ScanAiModels(ISet<string> excluded, CancellationToken token, PathScope? scope = null) =>
        ScanAiModels(excluded, token, scope, FileSystemTreeSource.Instance);

    internal static List<LargeFileItem> ScanAiModels(ISet<string> excluded, CancellationToken token,
        PathScope? scope, ITreeSource source)
    {
        var list = new List<LargeFileItem>();
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        var hfRoot = Environment.GetEnvironmentVariable("HF_HUB_CACHE")
            ?? Path.Combine(home, ".cache", "huggingface", "hub");
        if (Directory.Exists(hfRoot) && (scope == null || scope.Allows(hfRoot)))
        {
            foreach (var dir in source.Directories(hfRoot, "models--*", token).Committed())
            {
                token.ThrowIfCancellationRequested();
                if (excluded.Contains(dir) || scope?.CanDelete(dir) == false) continue;
                bool incomplete = false;
                var (bytes, mod) = FolderSizing.Measure(dir, token, () => incomplete = true);
                if (incomplete || bytes < LargeFileScanner.MinimumBytes) continue;
                var modelName = Path.GetFileName(dir).Replace("models--", "").Replace("--", "/");
                list.Add(new LargeFileItem
                {
                    FullPath = dir, Name = modelName, FolderDisplay = "Hugging Face Hub",
                    Bytes = bytes, LastModified = mod, Category = LargeFileCategory.AiModel,
                    SpecialLabel = "Modèle Hugging Face", SpecialLabelEn = "Hugging Face model",
                    SpecialExplanation = "Poids de modèle IA local stocké dans le cache Hugging Face Hub.",
                    SpecialExplanationEn = "Local AI model weights stored in the Hugging Face Hub cache.",
                });
            }
        }

        var ollamaBlobs = Path.Combine(home, ".ollama", "models", "blobs");
        if (Directory.Exists(ollamaBlobs) && !excluded.Contains(ollamaBlobs) && scope?.CanDelete(ollamaBlobs) != false)
        {
            bool incomplete = false;
            var (bytes, mod) = FolderSizing.Measure(ollamaBlobs, token, () => incomplete = true);
            if (!incomplete && bytes >= LargeFileScanner.MinimumBytes)
            {
                list.Add(new LargeFileItem
                {
                    FullPath = ollamaBlobs, Name = "Blobs de modèles Ollama", NameEn = "Ollama model blobs",
                    FolderDisplay = "Ollama (~/.ollama/models)",
                    Bytes = bytes, LastModified = mod, Category = LargeFileCategory.AiModel,
                    SpecialLabel = "Store Ollama", SpecialLabelEn = "Ollama store",
                    SpecialExplanation = "Poids de modèles téléchargés par Ollama.",
                    SpecialExplanationEn = "Model weights downloaded by Ollama.",
                });
            }
        }

        string[] weightStores =
        [
            Path.Combine(home, ".lmstudio", "models"),
            Path.Combine(home, ".cache", "lm-studio", "models"),
            Path.Combine(localApp, "nomic.ai", "GPT4All"),
            Path.Combine(home, "jan", "models"),
        ];

        foreach (var store in weightStores.Where(p => Directory.Exists(p) && scope?.Allows(p) != false))
        {
            try
            {
                foreach (var f in new DirectoryInfo(store).EnumerateFiles("*", new EnumerationOptions
                {
                    RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint,
                }))
                {
                    token.ThrowIfCancellationRequested();
                    if (f.Length < 50L * 1024 * 1024 || excluded.Contains(f.FullName) || scope?.CanDelete(f.FullName) == false) continue;
                    list.Add(new LargeFileItem
                    {
                        FullPath = f.FullName, Name = f.Name, FolderDisplay = "Modèle IA",
                        FolderDisplayEn = "AI model", FolderPath = Path.GetFileName(store),
                        Bytes = f.Length, LastModified = f.LastWriteTime, Category = LargeFileCategory.AiModel,
                        SpecialLabel = "Modèle IA local", SpecialLabelEn = "Local AI model",
                    });
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { }
        }
        return list;
    }

    public static void MarkDuplicates(List<LargeFileItem> items, CancellationToken token)
    {
        var files = items.Where(i => File.Exists(i.FullPath) && i.Category != LargeFileCategory.AiModel)
            .Select(i => new DuplicateCheckFile(i.FullPath, i.Bytes, i.LastModified, i.Category))
            .ToList();
        var groups = DuplicateCheck.FindDuplicates(files, token);
        var byPath = new Dictionary<string, LargeFileItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items) byPath[item.FullPath] = item;
        foreach (var group in groups)
        {
            for (int index = 0; index < group.Paths.Count; index++)
            {
                if (!byPath.TryGetValue(group.Paths[index], out var item)) continue;
                item.DuplicateGroupId = group.GroupId;
                item.DuplicateGroupCount = group.Paths.Count;
                item.IsDuplicateKeeper = string.Equals(group.Paths[index], group.KeeperPath, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public static void NormalizeDuplicateGroups(IEnumerable<LargeFileItem> items)
    {
        foreach (var group in items.Where(i => i.IsDuplicate).GroupBy(i => i.DuplicateGroupId).ToList())
        {
            var members = group.Where(i => File.Exists(i.FullPath)).ToList();
            if (members.Count < 2)
            {
                foreach (var item in group)
                {
                    item.DuplicateGroupId = null;
                    item.IsDuplicateKeeper = false;
                    item.DuplicateGroupCount = 0;
                }
                continue;
            }
            var keeper = members.FirstOrDefault(i => i.IsDuplicateKeeper) ?? members[0];
            foreach (var item in members)
            {
                item.DuplicateGroupCount = members.Count;
                item.IsDuplicateKeeper = ReferenceEquals(item, keeper);
            }
        }
    }
}
