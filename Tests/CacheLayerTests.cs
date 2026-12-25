using System.Text.Json;
using PurgeWin.Models;
using PurgeWin.Utilities;

internal static class CacheLayerTests
{
    public static void Run(Action<string, bool> check)
    {
        string catalogPath = Path.Combine(AppContext.BaseDirectory, "windows-cache-catalog.json");
        var entries = JsonSerializer.Deserialize<List<CatalogEntry>>(File.ReadAllText(catalogPath)) ?? [];
        var manualEntries = entries.Where(entry => entry.ManualOnly).ToList();

        check("Catalog contains both manual-only entries",
            manualEntries.Select(entry => entry.Key).OrderBy(key => key, StringComparer.Ordinal)
                .SequenceEqual(["directx-shader-cache", "gpu-driver-cache"]));
        check("Every manual-only entry has French and English steps and impact",
            manualEntries.All(entry => !string.IsNullOrWhiteSpace(entry.ManualStepsFr)
                && !string.IsNullOrWhiteSpace(entry.ManualStepsEn)
                && !string.IsNullOrWhiteSpace(entry.ManualImpactFr)
                && !string.IsNullOrWhiteSpace(entry.ManualImpactEn)));
        check("Non-manual catalog entries do not carry manual guidance",
            entries.Where(entry => !entry.ManualOnly).All(entry => string.IsNullOrWhiteSpace(entry.ManualStepsFr)
                && string.IsNullOrWhiteSpace(entry.ManualStepsEn)
                && string.IsNullOrWhiteSpace(entry.ManualImpactFr)
                && string.IsNullOrWhiteSpace(entry.ManualImpactEn)));

        var originalLanguage = Loc.CurrentLanguage;
        try
        {
            foreach (var language in new[] { "fr", "en", "zh" })
            {
                Loc.SetLanguage(language);
                check($"Manual-only entries have non-empty {language} steps and impact",
                    manualEntries.All(entry => !string.IsNullOrWhiteSpace(entry.ManualSteps)
                        && !string.IsNullOrWhiteSpace(entry.ManualImpact)));
                if (language == "zh")
                {
                    check("Chinese manual guidance is translated rather than English or French fallback",
                        manualEntries.All(entry => entry.ManualSteps != entry.ManualStepsEn
                            && entry.ManualImpact != entry.ManualImpactEn
                            && entry.ManualSteps != entry.ManualStepsFr
                            && entry.ManualImpact != entry.ManualImpactFr));
                }
            }

            var layers = new[] { CacheLayer.Safe, CacheLayer.CheckFirst, CacheLayer.ManualOnly };
            check("Layered filters are mutually exclusive and cover every catalog entry",
                entries.All(entry => layers.Count(layer => CacheLayerPolicy.Matches(entry, layer)) == 1));
            check("Safe and Check first filters never include manual-only entries",
                entries.Where(entry => !entry.ManualOnly).All(entry =>
                        !CacheLayerPolicy.Matches(entry, CacheLayer.ManualOnly)
                        && (CacheLayerPolicy.Matches(entry, CacheLayer.Safe)
                            || CacheLayerPolicy.Matches(entry, CacheLayer.CheckFirst)))
                && manualEntries.All(entry => CacheLayerPolicy.Matches(entry, CacheLayer.ManualOnly)
                    && !CacheLayerPolicy.Matches(entry, CacheLayer.Safe)
                    && !CacheLayerPolicy.Matches(entry, CacheLayer.CheckFirst)));
            check("Batch selection excludes manual-only entries and includes the other layers",
                entries.All(entry => CacheLayerPolicy.CanBatchSelect(entry) == !entry.ManualOnly));
            foreach (var layer in layers)
            {
                var visible = entries.Where(entry => CacheLayerPolicy.Matches(entry, layer)).ToList();
                var selectable = visible.Where(entry => CacheLayerPolicy.CanBatchSelect(entry)).ToList();
                check($"{layer} select-all only targets batch-selectable entries",
                    selectable.All(entry => !entry.ManualOnly)
                    && (layer == CacheLayer.ManualOnly ? selectable.Count == 0 : selectable.Count == visible.Count));
            }
        }
        finally
        {
            Loc.SetLanguage(originalLanguage);
        }
    }
}
