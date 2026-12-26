using System.Collections.Immutable;
using System.Reflection;
using System.Runtime.InteropServices;
using PurgeWin.Models;
using PurgeWin.Services;

internal static class PermanentPolicyTests
{
    private static string EnvironmentRoot(string name) =>
        Path.GetPathRoot(PathScope.Normalize(Environment.GetEnvironmentVariable(name)))
        ?? throw new InvalidOperationException($"Missing or invalid test root for {name}");

    private static readonly string LocalRoot = EnvironmentRoot("LOCALAPPDATA");
    private static readonly PathScope DefaultScope = new(
        [LocalRoot, EnvironmentRoot("APPDATA"), EnvironmentRoot("USERPROFILE")]);

    // Scope checks are lexical. These two distinct drives need not be mounted.
    private static readonly string[] OtherRoots = Enumerable.Range('A', 26)
        .Select(letter => $@"{(char)letter}:\")
        .Where(root => !DefaultScope.Contains(root))
        .Take(2).ToArray();
    private static readonly string KeepPath = Path.Combine(
        Environment.GetEnvironmentVariable("LOCALAPPDATA")!, "Keep");

    public static void Run(Action<string, bool> check)
    {
        var catalog = LoadCatalog();
        var byKey = catalog.ToDictionary(entry => entry.Key, StringComparer.Ordinal);
        var rules = PermanentPolicy.CacheRules.ToDictionary(rule => rule.Id, StringComparer.Ordinal);
        var devSpecs = DevCatalogRules.GlobalCaches.ToDictionary(spec => spec.Id, StringComparer.Ordinal);
        var devRules = PermanentPolicy.DevRules.ToDictionary(rule => rule.Id, StringComparer.Ordinal);

        CheckAllowlistShape(check, catalog, rules, devSpecs, devRules);
        CheckCatalogEntries(check, catalog, rules);
        CheckCacheForgeries(check, byKey, rules);
        CheckOriginsAndModes(check, byKey, rules, devSpecs);
        CheckEdge(check, byKey, rules);
        CheckConditionalSubpaths(check, byKey, rules, devSpecs, devRules);
        CheckDevRules(check, devSpecs, devRules);
        CheckDevForbidden(check, devSpecs);
        CheckCatalogDriftAndDuplicates(check, catalog, byKey, rules);
        CheckApprovedPlan(check, byKey, rules, devSpecs);
        CheckTargetScopeBoundaries(check, byKey, rules);
        CheckApprovedEdgePlan(check, byKey, rules);
        CheckForgeryBoundaries(check, byKey, rules);
        CheckImmutableArrayTampering(check, byKey, rules, devSpecs, catalog);
    }

    private static void CheckAllowlistShape(
        Action<string, bool> check, IReadOnlyList<CatalogEntry> catalog,
        IReadOnlyDictionary<string, PermanentRule> rules,
        IReadOnlyDictionary<string, DevGlobalCacheRule> devSpecs,
        IReadOnlyDictionary<string, PermanentRule> devRules)
    {
        string[] ordinary =
        [
            "chrome", "brave", "opera", "vivaldi", "arc", "zen", "firefox", "discord", "teams", "notion", "figma",
            "steam-htmlcache", "adobe-media-cache-files", "adobe-camera-raw", "capcut", "canva", "epic-games",
            "battlenet", "postman", "insomnia",
        ];
        string[] conditional = ["slack", "zoom", "edge"];
        string[] forbidden =
        [
            "user-temp", "windows-temp", "windows-update-download", "inet-cache", "crash-dumps", "wer-reports",
            "directx-shader-cache", "gpu-driver-cache", "spotify", "davinci-resolve", "ubisoft", "telegram-temp",
            "electron-updaters",
        ];

        var catalogKeys = new HashSet<string>(catalog.Select(entry => entry.Key), StringComparer.Ordinal);
        check("Shipped catalog contains all 36 unique entries", catalog.Count == 36 && catalogKeys.Count == 36);
        check("Compiled cache allowlist contains the 20 ordinary and 3 conditional entries",
            rules.Count == 23 && ordinary.All(rules.ContainsKey) && conditional.All(rules.ContainsKey));
        check("Compiled cache allowlist excludes every forbidden safe, manual and medium entry",
            forbidden.All(id => !rules.ContainsKey(id)));
        check("Every shipped catalog key is either allowlisted or explicitly forbidden",
            catalogKeys.SetEquals(ordinary.Concat(conditional).Concat(forbidden))
            && !ordinary.Concat(conditional).Any(forbidden.Contains));
        check("Cache rules lock app-cache source, folder mode and section",
            rules.Values.All(rule => rule.Source == PermanentSource.CacheCatalog
                && rule.Section == PermanentSection.AppCaches && rule.RawMode == "folder"
                && rule.Templates.Length > 0));
        check("Cache rule templates use only environment roots and single-component wildcards",
            rules.Values.All(rule => rule.Templates.Concat(rule.ExcludedTemplates)
                .All(template => IsLockedTemplate(template) && !template.Contains("**", StringComparison.Ordinal))));
        check("Only edge requires idle state and only slack and zoom carry explicit exclusions",
            rules.Values.Count(rule => rule.RequiresEdgeIdle) == 1 && rules["edge"].RequiresEdgeIdle
            && rules["slack"].ExcludedTemplates.SequenceEqual(new[] { "%APPDATA%\\Slack\\Service Worker\\CacheStorage" })
            && rules["zoom"].ExcludedTemplates.SequenceEqual(new[] { "%APPDATA%\\Zoom\\logs" })
            && rules.Values.Where(rule => rule.Id is not "slack" and not "zoom")
                .All(rule => rule.ExcludedTemplates.IsEmpty));

        string[] expectedDevIds =
        [
            "dev-npm", "dev-yarn", "dev-bun", "dev-pip", "dev-uv", "dev-cargo", "dev-go",
            "dev-jetbrains", "dev-composer", "dev-nuget-http", "dev-gradle", "dev-vscode", "dev-cursor",
        ];
        check("Compiled dev allowlist contains exactly the 13 permitted global caches",
            devRules.Count == 13
            && devRules.Keys.OrderBy(id => id, StringComparer.Ordinal)
                .SequenceEqual(expectedDevIds.OrderBy(id => id, StringComparer.Ordinal)));
        check("Dev allowlist rules lock dev-global section, folder mode and hard-link skipping",
            devRules.Values.All(rule => rule.Source == PermanentSource.DevCatalog
                && rule.Section == PermanentSection.DevGlobalCache && rule.RawMode == "folder"
                && rule.SkipHardLinks && rule.Templates.Length > 0));
        check("Dev global cache table keeps all 15 rules including pnpm and Playwright",
            devSpecs.Count == 15 && devSpecs.ContainsKey("dev-pnpm") && devSpecs.ContainsKey("dev-playwright"));
        check("Dev project artifact table keeps all 11 project rules",
            DevCatalogRules.ProjectArtifacts.Length == 11);
        check("Dev catalog rule collections and path arrays are immutable arrays",
            typeof(DevCatalogRules).GetProperty(nameof(DevCatalogRules.GlobalCaches))!.PropertyType
                == typeof(ImmutableArray<DevGlobalCacheRule>)
            && typeof(DevCatalogRules).GetProperty(nameof(DevCatalogRules.ProjectArtifacts))!.PropertyType
                == typeof(ImmutableArray<DevProjectArtifactRule>)
            && DevCatalogRules.GlobalCaches.All(spec => spec.Paths.GetType() == typeof(ImmutableArray<string>))
            && DevCatalogRules.ProjectArtifacts.All(rule => rule.RootMarkers.GetType() == typeof(ImmutableArray<string>)));
    }

    private static void CheckCatalogEntries(
        Action<string, bool> check, IReadOnlyList<CatalogEntry> catalog,
        IReadOnlyDictionary<string, PermanentRule> rules)
    {
        int allowlisted = 0, forbidden = 0;
        foreach (var entry in catalog)
        {
            if (rules.TryGetValue(entry.Key, out var rule))
            {
                allowlisted++;
                var rawPaths = new HashSet<string>(entry.Paths, StringComparer.Ordinal);
                var lockedPaths = new HashSet<string>(rule.Templates.Concat(rule.ExcludedTemplates), StringComparer.Ordinal);
                check($"Catalog {entry.Key} paths equal locked templates and exclusions",
                    rawPaths.SetEquals(lockedPaths) && entry.Paths.Count == lockedPaths.Count);
                check($"Catalog {entry.Key} is safe, folder-mode, non-manual and non-admin",
                    entry.Tag == "safe" && !entry.ManualOnly && !entry.NeedsAdmin && entry.Mode == "folder");

                foreach (var template in rule.Templates)
                {
                    var decision = PermanentPolicy.Evaluate(CacheCandidate(entry, template), Intent());
                    check($"Allowlisted cache {entry.Key} accepts locked template {template}",
                        decision.Allowed && decision.Disposition == CleanupDisposition.PermanentDelete
                        && decision.Rule is { } locked && locked.Id == entry.Key
                        && locked.Source == PermanentSource.CacheCatalog && locked.Templates.Contains(template)
                        && decision.Reason == PermanentDenyReason.None && decision.Detail.Length == 0);
                }
                foreach (var excluded in rule.ExcludedTemplates)
                {
                    check($"Conditional cache {entry.Key} rejects excluded template {excluded}",
                        IsDenied(PermanentPolicy.Evaluate(CacheCandidate(entry, excluded), Intent()),
                            PermanentDenyReason.ExcludedSubpath));
                }
            }
            else
            {
                forbidden++;
                var expected = entry.ManualOnly ? PermanentDenyReason.ManualOnly
                    : entry.Tag != "safe" ? PermanentDenyReason.TagNotSafe
                    : PermanentDenyReason.ForbiddenId;
                check($"Forbidden cache {entry.Key} is denied for all {entry.Paths.Count} paths with {expected}",
                    entry.Paths.Count > 0 && entry.Paths.All(path =>
                        IsDenied(PermanentPolicy.Evaluate(CacheCandidate(entry, path), Intent()), expected)));
            }
        }
        check("All 36 real catalog entries were verified item by item (23 allowlisted, 13 forbidden)",
            catalog.Count == 36 && allowlisted == 23 && forbidden == 13);
    }

    private static void CheckCacheForgeries(
        Action<string, bool> check, IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules)
    {
        var chrome = byKey["chrome"];
        var chromeTemplate = rules["chrome"].Templates[0];
        var intent = Intent();

        check("Forged safe tag on a medium catalog entry is denied",
            IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(byKey["windows-temp"], byKey["windows-temp"].Paths[0], rawTag: "safe"), intent),
                PermanentDenyReason.ForgedTag)
            && IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(byKey["spotify"], byKey["spotify"].Paths[0], rawTag: "safe"), intent),
                PermanentDenyReason.ForgedTag));
        check("Forged downgraded or mis-cased tag on an allowlisted cache is denied",
            IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, rawTag: "medium"), intent),
                PermanentDenyReason.ForgedTag)
            && IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, rawTag: "Safe"), intent),
                PermanentDenyReason.ForgedTag));

        check("Forged catalog keys are denied",
            IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, id: "chrome-fake"), intent),
                PermanentDenyReason.UnknownId)
            && IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, id: "Chrome"), intent),
                PermanentDenyReason.UnknownId)
            && IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, id: " "), intent),
                PermanentDenyReason.UnknownId));

        check("Forged sections are denied for cache candidates",
            IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate, section: PermanentSection.DevGlobalCache), intent),
                PermanentDenyReason.SectionNotEligible)
            && IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate, section: PermanentSection.DevProjectArtifact), intent),
                PermanentDenyReason.SectionNotEligible)
            && IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate, section: PermanentSection.Unknown), intent),
                PermanentDenyReason.SectionNotEligible));

        check("Unknown mode strings are denied rather than mapped to folder",
            IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, rawMode: "mystery"), intent),
                PermanentDenyReason.UnknownMode)
            && IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, rawMode: "Folder"), intent),
                PermanentDenyReason.UnknownMode)
            && IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, rawMode: ""), intent),
                PermanentDenyReason.UnknownMode));
        check("Mode mismatches between candidate and catalog are denied",
            IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate, rawMode: "contents"), intent),
                PermanentDenyReason.ModeMismatch)
            && IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(byKey["user-temp"], "%TEMP%", rawMode: "folder"), intent),
                PermanentDenyReason.ModeMismatch));

        string[] expandedTemplates =
        [
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\*",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\Default\\Cache",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Cache\\..\\..",
        ];
        check("Expanded, concrete or traversing path templates are denied",
            expandedTemplates.All(template => IsDenied(
                PermanentPolicy.Evaluate(CacheCandidate(chrome, template), intent),
                PermanentDenyReason.TemplateNotAllowed)));
        check("Empty template is denied",
            IsDenied(PermanentPolicy.Evaluate(CacheCandidate(chrome, "", segments: []), intent),
                PermanentDenyReason.InvalidTemplate));

        check("Shortened relative path cannot target the browser profile root",
            IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate,
                    segments: ["Google", "Chrome", "User Data", "Default"]), intent),
                PermanentDenyReason.RelativePathMismatch));
        check("Extended relative path beyond the cache root is denied",
            IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate,
                    segments: ["Google", "Chrome", "User Data", "Default", "Cache", "child"]), intent),
                PermanentDenyReason.RelativePathMismatch));
        check("Relative segments must match the locked leaf segment",
            IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate,
                    segments: ["Google", "Chrome", "User Data", "Default", "Code Cache"]), intent),
                PermanentDenyReason.RelativePathMismatch));
        check("Relative path traversal, separators and wildcards are rejected",
            IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate,
                    segments: ["Google", "Chrome", "User Data", "..", "Cache"]), intent),
                PermanentDenyReason.InvalidRelativePath)
            && IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate,
                    segments: ["Google", "Chrome", "User Data", "Default\\..", "Cache"]), intent),
                PermanentDenyReason.InvalidRelativePath)
            && IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate,
                    segments: ["Google", "Chrome", "User Data", "*", "Cache"]), intent),
                PermanentDenyReason.InvalidRelativePath)
            && IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate, segments: []), intent),
                PermanentDenyReason.InvalidRelativePath)
            && IsDenied(PermanentPolicy.Evaluate(
                CacheCandidate(chrome, chromeTemplate,
                    segments: ["Google", "Chrome", "", "Default", "Cache"]), intent),
                PermanentDenyReason.InvalidRelativePath));

        var arc = byKey["arc"];
        var arcTemplate = rules["arc"].Templates[0];
        check("Single-component package wildcard matches its concrete package folder",
            PermanentPolicy.Evaluate(CacheCandidate(arc, arcTemplate,
                segments: ["Packages", "TheBrowserCompany.Arc_abc123", "LocalCache", "Local", "Arc",
                    "User Data", "Default", "Cache"]), intent).Allowed);
        check("Single-component package wildcard rejects a different package prefix",
            IsDenied(PermanentPolicy.Evaluate(CacheCandidate(arc, arcTemplate,
                segments: ["Packages", "OtherCompany.Arc_abc123", "LocalCache", "Local", "Arc",
                    "User Data", "Default", "Cache"]), intent),
                PermanentDenyReason.RelativePathMismatch));
        check("Relative segment matching is case-insensitive like Windows paths",
            PermanentPolicy.Evaluate(CacheCandidate(chrome, chromeTemplate,
                segments: ["google", "chrome", "user data", "default", "cache"]), intent).Allowed);
        check("Candidate with missing template or segments fails closed",
            !PermanentPolicy.Evaluate(new PermanentCandidate(PermanentSource.CacheCatalog, "chrome",
                PermanentSection.AppCaches, "safe", "folder", null!, null!), intent).Allowed);
    }

    private static void CheckOriginsAndModes(
        Action<string, bool> check, IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules, IReadOnlyDictionary<string, DevGlobalCacheRule> devSpecs)
    {
        var chromeCandidate = CacheCandidate(byKey["chrome"], rules["chrome"].Templates[0]);
        var npmSpec = devSpecs["dev-npm"];
        var npmTemplate = PermanentPolicy.DevRules.First(rule => rule.Id == "dev-npm").Templates[0];
        var npmCandidate = DevCandidate(npmSpec, npmTemplate);
        var edgeCandidate = CacheCandidate(byKey["edge"], rules["edge"].Templates[0]);

        foreach (var origin in new[]
                 {
                     CleanupOrigin.InteractiveCleanHome, CleanupOrigin.InteractiveAppCaches,
                     CleanupOrigin.InteractiveDevTools,
                 })
        {
            check($"Interactive origin {origin} in Safe mode allows chrome",
                PermanentPolicy.Evaluate(chromeCandidate, Intent(origin: origin)).Allowed);
            check($"Interactive origin {origin} in Safe mode allows dev-npm",
                PermanentPolicy.Evaluate(npmCandidate, Intent(origin: origin)).Allowed);
        }

        foreach (var origin in new[]
                 {
                     CleanupOrigin.TrayQuickClean, CleanupOrigin.OnboardingQuickClean,
                     CleanupOrigin.ScheduledClean, CleanupOrigin.Unknown, (CleanupOrigin)99,
                 })
        {
            check($"Non-interactive origin {origin} is denied for chrome",
                IsDenied(PermanentPolicy.Evaluate(chromeCandidate, Intent(origin: origin)),
                    PermanentDenyReason.OriginNotInteractive));
            check($"Non-interactive origin {origin} is denied for dev-npm",
                IsDenied(PermanentPolicy.Evaluate(npmCandidate, Intent(origin: origin)),
                    PermanentDenyReason.OriginNotInteractive));
            check($"Non-interactive origin {origin} is denied for edge even when idle",
                IsDenied(PermanentPolicy.Evaluate(edgeCandidate, Intent(origin: origin, edge: EdgeIdleState.Idle)),
                    PermanentDenyReason.OriginNotInteractive));
        }

        check("Careful mode denies permanent deletion even for allowlisted chrome",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate, Intent(mode: CleanupMode.Careful)),
                PermanentDenyReason.ModeNotSafe));
        check("Careful mode denies permanent deletion for dev-npm",
            IsDenied(PermanentPolicy.Evaluate(npmCandidate, Intent(mode: CleanupMode.Careful)),
                PermanentDenyReason.ModeNotSafe));
        check("Unknown cleanup mode value is denied",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate, Intent(mode: (CleanupMode)42)),
                PermanentDenyReason.ModeNotSafe));
        check("Category version mismatch is denied",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate,
                    Intent(categoryVersion: PermanentPolicy.CategoryVersion + 1)),
                PermanentDenyReason.CategoryVersionMismatch)
            && IsDenied(PermanentPolicy.Evaluate(chromeCandidate, Intent(categoryVersion: 0)),
                PermanentDenyReason.CategoryVersionMismatch));
        check("Missing scope is denied",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate,
                    new PermanentIntent(CleanupOrigin.InteractiveAppCaches, CleanupMode.Safe, 1, null,
                        PermanentPolicy.CategoryVersion, EdgeIdleState.Idle)),
                PermanentDenyReason.InvalidIntent));
        check("Unknown candidate source is denied",
            IsDenied(PermanentPolicy.Evaluate(new PermanentCandidate(PermanentSource.Unknown, "chrome",
                    PermanentSection.AppCaches, "safe", "folder", rules["chrome"].Templates[0],
                    SegmentsFor(rules["chrome"].Templates[0])), Intent()),
                PermanentDenyReason.UnknownSource));
    }

    private static void CheckEdge(
        Action<string, bool> check, IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules)
    {
        var edge = byKey["edge"];
        var edgeRule = rules["edge"];
        foreach (var template in edgeRule.Templates)
        {
            var idle = PermanentPolicy.Evaluate(CacheCandidate(edge, template), Intent(edge: EdgeIdleState.Idle));
            var running = PermanentPolicy.Evaluate(CacheCandidate(edge, template), Intent(edge: EdgeIdleState.Running));
            var unknown = PermanentPolicy.Evaluate(CacheCandidate(edge, template), Intent(edge: EdgeIdleState.Unknown));
            check($"Edge template {template} is allowed only while Edge is idle",
                idle.Allowed && idle.Disposition == CleanupDisposition.PermanentDelete
                && idle.Rule is { RequiresEdgeIdle: true }
                && IsDenied(running, PermanentDenyReason.EdgeRunning)
                && running.Detail.Contains("running", StringComparison.OrdinalIgnoreCase)
                && IsDenied(unknown, PermanentDenyReason.EdgeUnknown)
                && unknown.Detail.Contains("unknown", StringComparison.OrdinalIgnoreCase));
        }
        check("Invalid Edge idle state is denied as unknown",
            IsDenied(PermanentPolicy.Evaluate(CacheCandidate(edge, edgeRule.Templates[0]),
                Intent(edge: (EdgeIdleState)42)), PermanentDenyReason.EdgeUnknown));
        check("Edge idle requirement does not block other allowlisted caches",
            PermanentPolicy.Evaluate(CacheCandidate(byKey["chrome"], rules["chrome"].Templates[0]),
                Intent(edge: EdgeIdleState.Running)).Allowed
            && PermanentPolicy.Evaluate(CacheCandidate(byKey["slack"], "%APPDATA%\\Slack\\Cache"),
                Intent(edge: EdgeIdleState.Unknown)).Allowed);
    }

    private static void CheckConditionalSubpaths(
        Action<string, bool> check, IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules, IReadOnlyDictionary<string, DevGlobalCacheRule> devSpecs,
        IReadOnlyDictionary<string, PermanentRule> devRules)
    {
        var devIntent = Intent(origin: CleanupOrigin.InteractiveDevTools);

        var slackRule = rules["slack"];
        var slack = byKey["slack"];
        check("Slack allows exactly its first three ordinary cache directories",
            slackRule.Templates.SequenceEqual(new[]
            {
                "%APPDATA%\\Slack\\Cache", "%APPDATA%\\Slack\\Code Cache", "%APPDATA%\\Slack\\GPUCache",
            })
            && slackRule.Templates.All(template =>
                PermanentPolicy.Evaluate(CacheCandidate(slack, template), Intent()).Allowed));
        check("Slack Service Worker CacheStorage is explicitly excluded",
            IsDenied(PermanentPolicy.Evaluate(CacheCandidate(slack, "%APPDATA%\\Slack\\Service Worker\\CacheStorage"),
                Intent()), PermanentDenyReason.ExcludedSubpath)
            && IsDenied(PermanentPolicy.Evaluate(CacheCandidate(slack, "%APPDATA%\\Slack\\Cache",
                segments: ["Slack", "Service Worker", "CacheStorage"]), Intent()), PermanentDenyReason.ExcludedSubpath)
            && !slackRule.Templates.Any(template =>
                template.Contains("Service Worker", StringComparison.OrdinalIgnoreCase)));

        var zoomRule = rules["zoom"];
        var zoom = byKey["zoom"];
        check("Zoom allows only data Cache and explicitly excludes logs",
            zoomRule.Templates.SequenceEqual(new[] { "%APPDATA%\\Zoom\\data\\Cache" })
            && PermanentPolicy.Evaluate(CacheCandidate(zoom, "%APPDATA%\\Zoom\\data\\Cache"), Intent()).Allowed
            && IsDenied(PermanentPolicy.Evaluate(CacheCandidate(zoom, "%APPDATA%\\Zoom\\logs"), Intent()),
                PermanentDenyReason.ExcludedSubpath)
            && IsDenied(PermanentPolicy.Evaluate(CacheCandidate(zoom, "%APPDATA%\\Zoom\\data\\Cache",
                segments: ["Zoom", "logs"]), Intent()), PermanentDenyReason.ExcludedSubpath));

        var nuget = devSpecs["dev-nuget-http"];
        check("NuGet HTTP cache allows only v3-cache and excludes NuGetScratch",
            devRules["dev-nuget-http"].Templates.SequenceEqual(new[] { "%LOCALAPPDATA%\\NuGet\\v3-cache" })
            && PermanentPolicy.Evaluate(DevCandidate(nuget, "%LOCALAPPDATA%\\NuGet\\v3-cache"), devIntent).Allowed
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(nuget, "%LOCALAPPDATA%\\Temp\\NuGetScratch"), devIntent),
                PermanentDenyReason.ExcludedSubpath));

        var gradle = devSpecs["dev-gradle"];
        check("Gradle allows only caches and excludes daemon",
            devRules["dev-gradle"].Templates.SequenceEqual(new[] { "%USERPROFILE%\\.gradle\\caches" })
            && PermanentPolicy.Evaluate(DevCandidate(gradle, "%USERPROFILE%\\.gradle\\caches"), devIntent).Allowed
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(gradle, "%USERPROFILE%\\.gradle\\daemon"), devIntent),
                PermanentDenyReason.ExcludedSubpath));

        foreach (var id in new[] { "dev-vscode", "dev-cursor" })
        {
            var spec = devSpecs[id];
            var rule = devRules[id];
            var root = id == "dev-vscode" ? "%APPDATA%\\Code" : "%APPDATA%\\Cursor";
            var excluded = $"{root}\\CachedExtensionVSIXs";
            check($"{id} allows its other caches and excludes CachedExtensionVSIXs",
                rule.ExcludedTemplates.SequenceEqual(new[] { excluded })
                && !rule.Templates.Contains(excluded)
                && rule.Templates.All(template =>
                    PermanentPolicy.Evaluate(DevCandidate(spec, template), devIntent).Allowed)
                && IsDenied(PermanentPolicy.Evaluate(DevCandidate(spec, excluded), devIntent),
                    PermanentDenyReason.ExcludedSubpath));
        }
    }

    private static void CheckDevRules(
        Action<string, bool> check, IReadOnlyDictionary<string, DevGlobalCacheRule> devSpecs,
        IReadOnlyDictionary<string, PermanentRule> devRules)
    {
        string[] allowedIds =
        [
            "dev-npm", "dev-yarn", "dev-bun", "dev-pip", "dev-uv", "dev-cargo", "dev-go",
            "dev-jetbrains", "dev-composer", "dev-nuget-http", "dev-gradle", "dev-vscode", "dev-cursor",
        ];
        var devIntent = Intent(origin: CleanupOrigin.InteractiveDevTools);
        int allowedCount = 0, forbiddenCount = 0;

        foreach (var spec in devSpecs.Values)
        {
            if (allowedIds.Contains(spec.Id, StringComparer.Ordinal))
            {
                allowedCount++;
                var rule = devRules[spec.Id];
                var lockedPaths = new HashSet<string>(
                    rule.Templates.Concat(rule.ExcludedTemplates), StringComparer.Ordinal);
                check($"Dev spec {spec.Id} paths match locked templates and exclusions",
                    spec.Paths.Length == lockedPaths.Count && spec.Paths.All(lockedPaths.Contains));
                foreach (var template in rule.Templates)
                {
                    var decision = PermanentPolicy.Evaluate(DevCandidate(spec, template), devIntent);
                    check($"Dev allowlist {spec.Id} accepts {template} with hard-link skipping",
                        decision.Allowed && decision.Disposition == CleanupDisposition.PermanentDelete
                        && decision.Rule is { } locked && locked.Id == spec.Id
                        && locked.Source == PermanentSource.DevCatalog
                        && locked.Section == PermanentSection.DevGlobalCache && locked.SkipHardLinks);
                }
                foreach (var excluded in rule.ExcludedTemplates)
                {
                    check($"Dev {spec.Id} rejects excluded subpath {excluded}",
                        IsDenied(PermanentPolicy.Evaluate(DevCandidate(spec, excluded), devIntent),
                            PermanentDenyReason.ExcludedSubpath));
                }
            }
            else
            {
                forbiddenCount++;
                var expectedHonest = spec.Level == SafetyLevel.Safe
                    ? PermanentDenyReason.ForbiddenId
                    : PermanentDenyReason.TagNotSafe;
                var expectedForged = spec.Level == SafetyLevel.Safe
                    ? PermanentDenyReason.ForbiddenId
                    : PermanentDenyReason.ForgedTag;
                check($"Dev rule {spec.Id} ranked {spec.Level} is denied for all {spec.Paths.Length} paths",
                    spec.Paths.Length > 0 && spec.Paths.All(path =>
                        IsDenied(PermanentPolicy.Evaluate(DevCandidate(spec, path), devIntent), expectedHonest)));
                check($"Dev rule {spec.Id} with forged safe tag is denied for all paths",
                    spec.Paths.Length > 0 && spec.Paths.All(path =>
                        IsDenied(PermanentPolicy.Evaluate(DevCandidate(spec, path, rawTag: "safe"), devIntent),
                            expectedForged)));
            }
        }
        check("All 15 dev global cache rules were verified (13 allowlisted, 2 forbidden)",
            devSpecs.Count == 15 && allowedCount == 13 && forbiddenCount == 2);

        var npm = devSpecs["dev-npm"];
        var npmTemplate = devRules["dev-npm"].Templates[0];
        check("Forged dev tag is denied",
            IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, npmTemplate, rawTag: "medium"), devIntent),
                PermanentDenyReason.ForgedTag));
        check("Forged dev id is denied",
            IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, npmTemplate, id: "dev-npm-fake"), devIntent),
                PermanentDenyReason.UnknownId)
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, npmTemplate, id: "dev-npm "), devIntent),
                PermanentDenyReason.UnknownId));
        check("Forged dev section is denied",
            IsDenied(PermanentPolicy.Evaluate(
                DevCandidate(npm, npmTemplate, section: PermanentSection.AppCaches), devIntent),
                PermanentDenyReason.SectionNotEligible)
            && IsDenied(PermanentPolicy.Evaluate(
                DevCandidate(npm, npmTemplate, section: PermanentSection.DevProjectArtifact), devIntent),
                PermanentDenyReason.SectionNotEligible)
            && IsDenied(PermanentPolicy.Evaluate(
                DevCandidate(npm, npmTemplate, section: PermanentSection.Unknown), devIntent),
                PermanentDenyReason.SectionNotEligible));
        check("Unknown dev mode is denied rather than mapped to folder",
            IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, npmTemplate, rawMode: "mystery"), devIntent),
                PermanentDenyReason.UnknownMode)
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, npmTemplate, rawMode: "contents"), devIntent),
                PermanentDenyReason.ModeMismatch));
        check("Expanded or traversing dev templates are denied",
            IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, "%LOCALAPPDATA%"), devIntent),
                PermanentDenyReason.TemplateNotAllowed)
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, "%APPDATA%"), devIntent),
                PermanentDenyReason.TemplateNotAllowed)
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, "%LOCALAPPDATA%\\pnpm\\store"), devIntent),
                PermanentDenyReason.TemplateNotAllowed)
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, "%LOCALAPPDATA%\\npm-cache\\.."), devIntent),
                PermanentDenyReason.TemplateNotAllowed));

        var jetbrains = devSpecs["dev-jetbrains"];
        var jetbrainsTemplate = "%LOCALAPPDATA%\\JetBrains\\*\\caches";
        check("JetBrains wildcard matches exactly one concrete IDE folder",
            PermanentPolicy.Evaluate(DevCandidate(jetbrains, jetbrainsTemplate,
                segments: ["JetBrains", "IntelliJIdea2024.1", "caches"]), devIntent).Allowed
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(jetbrains, jetbrainsTemplate,
                segments: ["JetBrains", "a", "b", "caches"]), devIntent),
                PermanentDenyReason.RelativePathMismatch)
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(jetbrains, jetbrainsTemplate,
                segments: ["JetBrains", "IntelliJIdea2024.1", "cache"]), devIntent),
                PermanentDenyReason.RelativePathMismatch));
        check("Dev relative paths reject traversal and extra segments",
            IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, npmTemplate,
                segments: ["..", "npm-cache"]), devIntent),
                PermanentDenyReason.InvalidRelativePath)
            && IsDenied(PermanentPolicy.Evaluate(DevCandidate(npm, npmTemplate,
                segments: ["npm-cache", "child"]), devIntent),
                PermanentDenyReason.RelativePathMismatch));
    }

    private static void CheckDevForbidden(
        Action<string, bool> check, IReadOnlyDictionary<string, DevGlobalCacheRule> devSpecs)
    {
        var devIntent = Intent(origin: CleanupOrigin.InteractiveDevTools);
        var pnpm = devSpecs["dev-pnpm"];
        check("dev-pnpm is denied for every path even when honestly tagged and absent from the allowlist",
            pnpm.Paths.Length > 0 && pnpm.Paths.All(path =>
                IsDenied(PermanentPolicy.Evaluate(DevCandidate(pnpm, path), devIntent),
                    PermanentDenyReason.TagNotSafe))
            && !PermanentPolicy.DevRules.Any(rule => rule.Id == "dev-pnpm"));
        var playwright = devSpecs["dev-playwright"];
        check("dev-playwright is denied for every path even when honestly tagged and absent from the allowlist",
            playwright.Paths.Length > 0 && playwright.Paths.All(path =>
                IsDenied(PermanentPolicy.Evaluate(DevCandidate(playwright, path), devIntent),
                    PermanentDenyReason.TagNotSafe))
            && !PermanentPolicy.DevRules.Any(rule => rule.Id == "dev-playwright"));

        int projectCount = 0;
        foreach (var rule in DevCatalogRules.ProjectArtifacts)
        {
            projectCount++;
            var artifact = new PermanentCandidate(PermanentSource.DevCatalog, rule.Folder,
                PermanentSection.DevProjectArtifact, TagOf(rule.Level), "folder",
                $"%USERPROFILE%\\project\\{rule.Folder}", ["project", rule.Folder]);
            check($"Project artifact {rule.Folder} is denied as a non-global section",
                IsDenied(PermanentPolicy.Evaluate(artifact, devIntent), PermanentDenyReason.SectionNotEligible));
            var forgedSection = new PermanentCandidate(PermanentSource.DevCatalog, rule.Folder,
                PermanentSection.DevGlobalCache, TagOf(rule.Level), "folder",
                $"%USERPROFILE%\\project\\{rule.Folder}", ["project", rule.Folder]);
            check($"Project artifact {rule.Folder} forged as a global cache is denied",
                !PermanentPolicy.Evaluate(forgedSection, devIntent).Allowed);
        }
        check("All 11 project build artifact rules are denied for permanent deletion",
            projectCount == 11 && DevCatalogRules.ProjectArtifacts.Any(rule => rule.Folder == "node_modules"));

        var avd = new PermanentCandidate(PermanentSource.DevCatalog, "avd:Pixel",
            PermanentSection.DevAndroidAvd, "medium", "folder",
            "%USERPROFILE%\\.android\\avd\\Pixel.avd", [".android", "avd", "Pixel.avd"]);
        check("Android AVD is denied for permanent deletion",
            IsDenied(PermanentPolicy.Evaluate(avd, devIntent), PermanentDenyReason.SectionNotEligible));
        var worktree = new PermanentCandidate(PermanentSource.DevCatalog, $"wt:{LocalRoot}worktree",
            PermanentSection.DevOrphanWorktree, "medium", "folder",
            "%USERPROFILE%\\.cursor\\worktrees\\sample", [".cursor", "worktrees", "sample"]);
        check("AI worktree is denied for permanent deletion",
            IsDenied(PermanentPolicy.Evaluate(worktree, devIntent), PermanentDenyReason.SectionNotEligible));
        var forgedWorktree = new PermanentCandidate(PermanentSource.DevCatalog, "wt:sample",
            PermanentSection.DevGlobalCache, "safe", "folder",
            "%USERPROFILE%\\.cursor\\worktrees\\sample", [".cursor", "worktrees", "sample"]);
        check("AI worktree forged into the global cache section is denied",
            IsDenied(PermanentPolicy.Evaluate(forgedWorktree, devIntent), PermanentDenyReason.UnknownId));
    }

    private static void CheckCatalogDriftAndDuplicates(
        Action<string, bool> check, IReadOnlyList<CatalogEntry> catalog,
        IReadOnlyDictionary<string, CatalogEntry> byKey, IReadOnlyDictionary<string, PermanentRule> rules)
    {
        var chrome = byKey["chrome"];
        var chromeTemplate = rules["chrome"].Templates[0];
        var chromeCandidate = CacheCandidate(chrome, chromeTemplate);
        var intent = Intent();

        var extraPath = catalog.Select(entry => entry.Key == "chrome"
            ? CloneEntry(entry, paths: [.. entry.Paths, "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\Evil"])
            : entry).ToList();
        check("Catalog path drift is denied for a locked template",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, extraPath),
                PermanentDenyReason.CatalogDrift));
        check("Catalog path drift is denied even when the candidate uses the drifted path",
            IsDenied(PermanentPolicy.Evaluate(
                    CacheCandidate(chrome, "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\Evil"), intent, extraPath),
                PermanentDenyReason.CatalogDrift));

        var missingPath = catalog.Select(entry => entry.Key == "chrome"
            ? CloneEntry(entry, paths: entry.Paths
                .Where(path => !path.EndsWith("ShaderCache", StringComparison.Ordinal)).ToArray())
            : entry).ToList();
        check("Removing a catalog template is denied as drift",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, missingPath),
                PermanentDenyReason.CatalogDrift));

        var driftedMode = catalog.Select(entry => entry.Key == "chrome"
            ? CloneEntry(entry, mode: "contents") : entry).ToList();
        check("Catalog mode drift is denied",
            IsDenied(PermanentPolicy.Evaluate(
                    CacheCandidate(chrome, chromeTemplate, rawMode: "contents"), intent, driftedMode),
                PermanentDenyReason.CatalogDrift)
            && IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, driftedMode),
                PermanentDenyReason.ModeMismatch));

        var unknownCatalogMode = catalog.Select(entry => entry.Key == "chrome"
            ? CloneEntry(entry, mode: "mystery") : entry).ToList();
        check("Unknown catalog mode is denied without falling back to folder",
            IsDenied(PermanentPolicy.Evaluate(
                    CacheCandidate(chrome, chromeTemplate, rawMode: "mystery"), intent, unknownCatalogMode),
                PermanentDenyReason.UnknownMode));

        var manualDrift = catalog.Select(entry => entry.Key == "chrome"
            ? CloneEntry(entry, manualOnly: true) : entry).ToList();
        check("Catalog manual-only drift is denied",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, manualDrift),
                PermanentDenyReason.ManualOnly));
        var adminDrift = catalog.Select(entry => entry.Key == "chrome"
            ? CloneEntry(entry, needsAdmin: true) : entry).ToList();
        check("Catalog admin drift is denied",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, adminDrift),
                PermanentDenyReason.NeedsAdmin));

        var extraEntry = catalog.Concat(
        [
            CloneEntry(chrome, key: "extra-safe-cache", paths: ["%LOCALAPPDATA%\\ExtraSafe"]),
        ]).ToList();
        check("Unlisted safe catalog entry is denied",
            IsDenied(PermanentPolicy.Evaluate(new PermanentCandidate(PermanentSource.CacheCatalog,
                    "extra-safe-cache", PermanentSection.AppCaches, "safe", "folder",
                    "%LOCALAPPDATA%\\ExtraSafe", ["ExtraSafe"]), intent, extraEntry),
                PermanentDenyReason.ForbiddenId));

        var duplicateList = catalog.Concat([CloneEntry(chrome)]).ToList();
        check("Duplicate catalog key is denied",
            IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, duplicateList),
                PermanentDenyReason.DuplicateId));

        const string duplicateJson = """
        [
          {"key":"chrome","tag":"safe","mode":"folder","paths":["%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Cache"]},
          {"key":"chrome","tag":"safe","mode":"folder","paths":["%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Cache"]}
        ]
        """;
        var parsedDuplicates = PermanentPolicy.ParseCatalog(duplicateJson);
        check("Duplicate key in raw JSON is detected",
            parsedDuplicates.Count == 2
            && IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, parsedDuplicates),
                PermanentDenyReason.DuplicateId));

        const string duplicatePropertyJson = """
        [
          {"key":"chrome","tag":"safe","tag":"medium","mode":"folder","paths":["%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Cache"]}
        ]
        """;
        var parsedDuplicateProperty = PermanentPolicy.ParseCatalog(duplicatePropertyJson);
        check("Duplicate property names inside a JSON catalog object fail closed",
            parsedDuplicateProperty.Count == 0
            && IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, parsedDuplicateProperty),
                PermanentDenyReason.UnknownId));
        const string mixedDuplicatePropertyJson = """
        [
          {"key":"chrome","tag":"safe","paths":["%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Cache"]},
          {"key":"brave","tag":"safe","tag":"safe","paths":["%LOCALAPPDATA%\\BraveSoftware\\Brave-Browser\\User Data\\*\\Cache"]}
        ]
        """;
        check("One duplicate-property catalog object rejects the whole catalog",
            PermanentPolicy.ParseCatalog(mixedDuplicatePropertyJson).Count == 0);

        string[] emptyOrMalformedCatalogs =
        [
            "[]",
            "{}",
            "[null]",
            "[{}]",
            """[{"key":"","tag":"safe","paths":["%LOCALAPPDATA%\\X"]}]""",
            """[{"key":"chrome","tag":"","paths":["%LOCALAPPDATA%\\X"]}]""",
            """[{"key":"chrome","tag":"safe","paths":[]}]""",
            """[{"key":"chrome","tag":"safe","paths":[""]}]""",
            """[{"key":"chrome","tag":"safe","paths":["%LOCALAPPDATA%\\X",null]}]""",
            """[{"key":"chrome","tag":"safe","paths":["%LOCALAPPDATA%\\X"]},null]""",
        ];
        check("Empty, null or malformed catalog entries fail closed", emptyOrMalformedCatalogs.All(json =>
        {
            var parsed = PermanentPolicy.ParseCatalog(json);
            return parsed.Count == 0
                && IsDenied(PermanentPolicy.Evaluate(chromeCandidate, intent, parsed), PermanentDenyReason.UnknownId);
        }));
        check("Missing or invalid catalog JSON fails closed",
            !PermanentPolicy.Evaluate(chromeCandidate, intent, PermanentPolicy.ParseCatalog("not json")).Allowed
            && !PermanentPolicy.Evaluate(chromeCandidate, intent, []).Allowed);
    }

    private static void CheckApprovedPlan(
        Action<string, bool> check, IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules, IReadOnlyDictionary<string, DevGlobalCacheRule> devSpecs)
    {
        var candidate = CacheCandidate(byKey["chrome"], rules["chrome"].Templates[0]);
        var otherCandidate = CacheCandidate(byKey["chrome"], rules["chrome"].Templates[1]);
        var protectedPath = Path.Combine(OtherRoots[0], "Protected");
        var scope = new PathScope([LocalRoot, OtherRoots[0]], [KeepPath, protectedPath]);
        var intent = Intent(origin: CleanupOrigin.InteractiveCleanHome, revision: 7, scope: scope);
        var selectionFingerprint = PermanentPolicy.ComputeSelectionFingerprint(candidate);
        var plan = Approve(candidate, intent, "inventory-abc");
        var expectedTarget = ExpectedTargetPath(candidate.Template, candidate.RelativeSegments);
        check("Approve binds the exact candidate selection, target, scope and fingerprints",
            plan is not null && plan.Rule.Id == "chrome" && plan.InventoryFingerprint == "inventory-abc"
            && plan.CategoryVersion == PermanentPolicy.CategoryVersion && plan.ModeRevision == 7
            && plan.Template == candidate.Template
            && plan.RelativeSegments.SequenceEqual(candidate.RelativeSegments)
            && plan.TargetPath == expectedTarget
            && plan.SelectionFingerprint == selectionFingerprint
            && plan.ScopeRoots.SequenceEqual(scope.Roots)
            && plan.ScopeExclusions.SequenceEqual(scope.Excluded)
            && plan.ExclusionFingerprint == PermanentPolicy.ComputeExclusionFingerprint(scope.Excluded));
        check("Selection fingerprint changes when the candidate template or segments change",
            selectionFingerprint != PermanentPolicy.ComputeSelectionFingerprint(otherCandidate)
            && selectionFingerprint != PermanentPolicy.ComputeSelectionFingerprint(
                CacheCandidate(byKey["chrome"], candidate.Template,
                    segments: ["Google", "Chrome", "User Data", "Other", "Cache"])));
        var changedSelectionCandidate = CacheCandidate(byKey["chrome"], candidate.Template,
            segments: ["Google", "Chrome", "User Data", "Other", "Cache"]);
        check("Approve rejects a selection fingerprint captured for a different candidate",
            PermanentPolicy.Approve(candidate, intent,
                PermanentPolicy.ComputeSelectionFingerprint(otherCandidate), "inventory-abc") is null
            && PermanentPolicy.Approve(otherCandidate, intent, selectionFingerprint, "inventory-abc") is null
            && PermanentPolicy.Approve(changedSelectionCandidate, intent, selectionFingerprint,
                "inventory-abc") is null);
        check("Approve requires a non-empty expected selection fingerprint",
            PermanentPolicy.Approve(candidate, intent, "", "inventory-abc") is null
            && PermanentPolicy.Approve(candidate, intent, " ", "inventory-abc") is null
            && PermanentPolicy.Approve(candidate, intent, null!, "inventory-abc") is null);
        check("Exclusion fingerprint changes when the exclusion snapshot changes",
            PermanentPolicy.ComputeExclusionFingerprint(scope.Excluded)
            != PermanentPolicy.ComputeExclusionFingerprint([KeepPath]));
        check("Exclusion fingerprint is order and case insensitive",
            PermanentPolicy.ComputeExclusionFingerprint([KeepPath, protectedPath])
            == PermanentPolicy.ComputeExclusionFingerprint([protectedPath.ToLowerInvariant(), KeepPath.ToLowerInvariant()]));
        check("Approve returns null for denied candidates",
            Approve(candidate,
                Intent(origin: CleanupOrigin.TrayQuickClean, revision: 7, scope: scope), "inventory-abc") is null
            && Approve(candidate,
                Intent(mode: CleanupMode.Careful, revision: 7, scope: scope), "inventory-abc") is null
            && Approve(candidate,
                Intent(categoryVersion: PermanentPolicy.CategoryVersion + 1, revision: 7, scope: scope),
                "inventory-abc") is null);
        check("Approve requires a non-empty inventory fingerprint",
            Approve(candidate, intent, " ") is null
            && Approve(candidate, intent, "") is null);

        var matchingScope = new PathScope(scope.Roots.Reverse(),
            scope.Excluded.Reverse().Select(path => path.ToLowerInvariant()));
        var oncePlan = Approve(candidate, intent, "inventory-abc")!;
        check("TryConsume succeeds once with matching selection, revision, scope and category version",
            Consume(oncePlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));
        check("Replaying a consumed plan is rejected",
            !Consume(oncePlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));

        var selectionPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Changing the selection fingerprint after approval rejects and consumes the plan",
            !selectionPlan.TryConsume(7, matchingScope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle,
                PermanentPolicy.ComputeSelectionFingerprint(otherCandidate),
                PermanentPolicy.ComputeExclusionFingerprint(matchingScope.Excluded), "inventory-abc")
            && !Consume(selectionPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));
        var emptySelectionPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Missing or empty selection fingerprint is rejected by TryConsume",
            !emptySelectionPlan.TryConsume(7, matchingScope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle,
                null, PermanentPolicy.ComputeExclusionFingerprint(matchingScope.Excluded), "inventory-abc")
            && !Consume(emptySelectionPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));
        var inventoryPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Changing the inventory fingerprint at consumption rejects and consumes the plan",
            !inventoryPlan.TryConsume(7, matchingScope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle,
                selectionFingerprint, PermanentPolicy.ComputeExclusionFingerprint(matchingScope.Excluded),
                "inventory-changed")
            && !Consume(inventoryPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));
        var emptyInventoryPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Missing or empty inventory fingerprint is rejected by TryConsume",
            !emptyInventoryPlan.TryConsume(7, matchingScope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle,
                selectionFingerprint, PermanentPolicy.ComputeExclusionFingerprint(matchingScope.Excluded), null)
            && !Consume(emptyInventoryPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));

        var revisionPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Changing ModeRevision after a mode switch invalidates the plan",
            !Consume(revisionPlan, candidate, 8, matchingScope, PermanentPolicy.CategoryVersion));
        check("A failed consume attempt still consumes the plan",
            !Consume(revisionPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));

        var diskPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Switching the disk scope invalidates the plan",
            !Consume(diskPlan, candidate, 7, new PathScope([OtherRoots[0]], scope.Excluded),
                PermanentPolicy.CategoryVersion));
        var extraRootPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Adding a disk to the scope invalidates the plan",
            !Consume(extraRootPlan, candidate, 7, new PathScope(scope.Roots.Append(OtherRoots[1]), scope.Excluded),
                PermanentPolicy.CategoryVersion));
        var exclusionPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Changing the exclusion snapshot invalidates the plan",
            !Consume(exclusionPlan, candidate, 7, new PathScope(scope.Roots, [KeepPath]),
                PermanentPolicy.CategoryVersion));
        var exclusionFingerprintPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Supplying a mismatched exclusion fingerprint rejects and consumes the plan",
            !exclusionFingerprintPlan.TryConsume(7, matchingScope, PermanentPolicy.CategoryVersion,
                EdgeIdleState.Idle, selectionFingerprint,
                PermanentPolicy.ComputeExclusionFingerprint([KeepPath]), "inventory-abc")
            && !Consume(exclusionFingerprintPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));
        var emptyExclusionFingerprintPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Missing or empty exclusion fingerprint is rejected by TryConsume",
            !emptyExclusionFingerprintPlan.TryConsume(7, matchingScope, PermanentPolicy.CategoryVersion,
                EdgeIdleState.Idle, selectionFingerprint, null, "inventory-abc")
            && !Consume(emptyExclusionFingerprintPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));
        var versionPlan = Approve(candidate, intent, "inventory-abc")!;
        check("Changing the category version invalidates the plan",
            !Consume(versionPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion + 1));
        var nullScopePlan = Approve(candidate, intent, "inventory-abc")!;
        check("Missing current scope is rejected by TryConsume",
            !nullScopePlan.TryConsume(7, null, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle,
                selectionFingerprint, PermanentPolicy.ComputeExclusionFingerprint(scope.Excluded), "inventory-abc"));
        var emptyScopePlan = Approve(candidate, intent, "inventory-abc")!;
        check("Empty current scope roots are rejected by TryConsume",
            !Consume(emptyScopePlan, candidate, 7, new PathScope([]), PermanentPolicy.CategoryVersion));

        var rootsAttackScope = new PathScope([LocalRoot], []);
        var rootsAttackPlan = Approve(candidate,
            Intent(scope: rootsAttackScope, revision: 9), "inventory-attack");
        var rootsArray = rootsAttackScope.Roots as string[];
        if (rootsArray is not null) rootsArray[0] = OtherRoots[0];
        check("Cast-mutating the original PathScope.Roots from C: to D: cannot authorize a D: plan",
            rootsAttackPlan is not null
            && rootsArray is not null && rootsAttackScope.Roots.Count == 1 && rootsAttackScope.Roots[0] == OtherRoots[0]
            && rootsAttackPlan.ScopeRoots.SequenceEqual(new[] { LocalRoot })
            && !rootsAttackPlan.TryConsume(9, rootsAttackScope, PermanentPolicy.CategoryVersion,
                EdgeIdleState.Idle, selectionFingerprint,
                PermanentPolicy.ComputeExclusionFingerprint(rootsAttackScope.Excluded), "inventory-attack"));

        var exclusionAttackScope = new PathScope([LocalRoot], [KeepPath]);
        var exclusionAttackPlan = Approve(candidate,
            Intent(scope: exclusionAttackScope, revision: 10), "inventory-attack")!;
        var exclusionArray = exclusionAttackScope.Excluded as string[];
        if (exclusionArray is not null) exclusionArray[0] = Path.Combine(LocalRoot, "Other");
        var originalExclusionFingerprint = PermanentPolicy.ComputeExclusionFingerprint([KeepPath]);
        check("Cast-mutating the original PathScope.Excluded cannot slip past the exclusion snapshot",
            exclusionArray is not null && exclusionAttackScope.Excluded[0] == Path.Combine(LocalRoot, "Other")
            && exclusionAttackPlan.ScopeExclusions.SequenceEqual(new[] { KeepPath })
            && !exclusionAttackPlan.TryConsume(10, exclusionAttackScope, PermanentPolicy.CategoryVersion,
                EdgeIdleState.Idle, selectionFingerprint, originalExclusionFingerprint, "inventory-attack")
            && !exclusionAttackPlan.TryConsume(10, new PathScope([LocalRoot], [KeepPath]),
                PermanentPolicy.CategoryVersion, EdgeIdleState.Idle, selectionFingerprint, originalExclusionFingerprint,
                "inventory-attack"));

        var concurrentPlan = Approve(candidate, intent, "inventory-abc")!;
        var concurrentExclusionFingerprint = PermanentPolicy.ComputeExclusionFingerprint(matchingScope.Excluded);
        int successes = 0;
        Parallel.For(0, 32, _ =>
        {
            if (concurrentPlan.TryConsume(7, matchingScope, PermanentPolicy.CategoryVersion,
                    EdgeIdleState.Idle, selectionFingerprint, concurrentExclusionFingerprint, "inventory-abc"))
                Interlocked.Increment(ref successes);
        });
        check("Concurrent TryConsume calls allow exactly one consumption",
            successes == 1
            && !Consume(concurrentPlan, candidate, 7, matchingScope, PermanentPolicy.CategoryVersion));

        var npmSpec = devSpecs["dev-npm"];
        var npmTemplate = PermanentPolicy.DevRules.First(rule => rule.Id == "dev-npm").Templates[0];
        var devCandidate = DevCandidate(npmSpec, npmTemplate);
        var devIntent = Intent(origin: CleanupOrigin.InteractiveDevTools, revision: 3, scope: scope);
        var devPlan = Approve(devCandidate, devIntent, "dev-inventory");
        check("Approved dev plan locks the dev rule, template, target, skips hard links and consumes once",
            devPlan is { Rule.Id: "dev-npm", Rule.SkipHardLinks: true }
            && devPlan.Template == npmTemplate
            && devPlan.TargetPath == ExpectedTargetPath(npmTemplate, devCandidate.RelativeSegments)
            && Consume(devPlan, devCandidate, 3, matchingScope, PermanentPolicy.CategoryVersion)
            && !Consume(devPlan, devCandidate, 3, matchingScope, PermanentPolicy.CategoryVersion));
    }

    private static void CheckTargetScopeBoundaries(
        Action<string, bool> check, IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules)
    {
        var candidate = CacheCandidate(byKey["chrome"], rules["chrome"].Templates[0]);
        var normalScope = DefaultScope;
        var plan = Approve(candidate, Intent(scope: normalScope, revision: 11), "inventory-scope");
        check("Normal allowlisted target inside the scope is approved", plan is not null);
        var targetPath = plan!.TargetPath;
        var targetRoot = Path.GetPathRoot(targetPath)!;
        var otherRoot = OtherRoots[0];

        var outOfScope = new PathScope([otherRoot]);
        check("Evaluate rejects a normalized target outside the scope roots",
            IsDenied(PermanentPolicy.Evaluate(candidate, Intent(scope: outOfScope)),
                PermanentDenyReason.TargetOutOfScope));
        check("Approve rejects a normalized target outside the scope roots",
            Approve(candidate, Intent(scope: outOfScope, revision: 11), "inventory-scope") is null);

        var emptyScope = new PathScope([]);
        check("Evaluate rejects an empty root scope",
            IsDenied(PermanentPolicy.Evaluate(candidate, Intent(scope: emptyScope)),
                PermanentDenyReason.EmptyScope));
        check("Approve rejects an empty root scope",
            Approve(candidate, Intent(scope: emptyScope, revision: 11), "inventory-scope") is null);

        var exactExcluded = new PathScope([targetRoot], [targetPath]);
        check("Evaluate rejects a target that is itself an excluded directory",
            IsDenied(PermanentPolicy.Evaluate(candidate, Intent(scope: exactExcluded)),
                PermanentDenyReason.ExcludedTarget));
        check("Approve rejects a target that is itself an excluded directory",
            Approve(candidate, Intent(scope: exactExcluded, revision: 11), "inventory-scope") is null);

        var childExcluded = new PathScope([targetRoot], [Path.Combine(targetPath, "child")]);
        check("Evaluate rejects a target that contains an excluded descendant",
            IsDenied(PermanentPolicy.Evaluate(candidate, Intent(scope: childExcluded)),
                PermanentDenyReason.ExcludedTarget));
        check("Approve rejects a target that contains an excluded descendant",
            Approve(candidate, Intent(scope: childExcluded, revision: 11), "inventory-scope") is null);

        var parent = Path.GetDirectoryName(targetPath);
        if (!string.IsNullOrEmpty(parent))
        {
            var parentExcluded = new PathScope([targetRoot], [parent]);
            check("Evaluate rejects a target nested inside an excluded directory",
                IsDenied(PermanentPolicy.Evaluate(candidate, Intent(scope: parentExcluded)),
                    PermanentDenyReason.ExcludedTarget));
            check("Approve rejects a target nested inside an excluded directory",
                Approve(candidate, Intent(scope: parentExcluded, revision: 11),
                    "inventory-scope") is null);
        }

        check("PathScope.CanDelete refuses empty root scopes and excluded targets",
            !emptyScope.CanDelete(targetPath) && !exactExcluded.CanDelete(targetPath)
            && !childExcluded.CanDelete(targetPath) && normalScope.CanDelete(targetPath));
    }

    private static void CheckApprovedEdgePlan(
        Action<string, bool> check, IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules)
    {
        var candidate = CacheCandidate(byKey["edge"], rules["edge"].Templates[0]);
        var scope = DefaultScope;
        var idleIntent = Intent(scope: scope, revision: 5, edge: EdgeIdleState.Idle);
        var runningIntent = Intent(scope: scope, revision: 5, edge: EdgeIdleState.Running);
        var unknownIntent = Intent(scope: scope, revision: 5, edge: EdgeIdleState.Unknown);
        check("Edge permanent plan cannot be approved while Edge is running or unknown",
            Approve(candidate, runningIntent, "inventory-edge") is null
            && Approve(candidate, unknownIntent, "inventory-edge") is null);

        var runningPlan = Approve(candidate, idleIntent, "inventory-edge")!;
        check("Edge plan approved while idle is rejected if Edge becomes Running and is consumed",
            !Consume(runningPlan, candidate, 5, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Running)
            && !Consume(runningPlan, candidate, 5, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle));
        var unknownPlan = Approve(candidate, idleIntent, "inventory-edge")!;
        check("Edge plan approved while idle is rejected if Edge state becomes Unknown and is consumed",
            !Consume(unknownPlan, candidate, 5, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Unknown)
            && !Consume(unknownPlan, candidate, 5, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle));
        var invalidIdlePlan = Approve(candidate, idleIntent, "inventory-edge")!;
        check("Edge plan rejects an out-of-range idle state at consumption",
            !Consume(invalidIdlePlan, candidate, 5, scope, PermanentPolicy.CategoryVersion, (EdgeIdleState)42)
            && !Consume(invalidIdlePlan, candidate, 5, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle));
        var idlePlan = Approve(candidate, idleIntent, "inventory-edge")!;
        check("Edge plan consumes exactly once while Edge remains Idle",
            Consume(idlePlan, candidate, 5, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle)
            && !Consume(idlePlan, candidate, 5, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle));

        var chromeCandidate = CacheCandidate(byKey["chrome"], rules["chrome"].Templates[0]);
        var chromePlan = Approve(chromeCandidate, runningIntent, "inventory-chrome")!;
        check("Non-Edge plans ignore the Edge idle state during consumption",
            Consume(chromePlan, chromeCandidate, 5, scope, PermanentPolicy.CategoryVersion, EdgeIdleState.Running));
        var chromeUnknownPlan = Approve(chromeCandidate, unknownIntent, "inventory-chrome")!;
        check("Non-Edge plans also consume when the Edge state is Unknown",
            Consume(chromeUnknownPlan, chromeCandidate, 5, scope, PermanentPolicy.CategoryVersion,
                EdgeIdleState.Unknown));
    }

    private static void CheckForgeryBoundaries(
        Action<string, bool> check, IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules)
    {
        var planType = typeof(PermanentPolicy.ApprovedPermanentPlan);
        check("ApprovedPermanentPlan is a sealed nested class",
            planType.IsNested && planType.IsNestedPublic && planType.IsSealed && !planType.IsAbstract);
        var constructors = planType.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        check("ApprovedPermanentPlan exposes no public or internal constructor",
            constructors.Length > 0 && constructors.All(constructor =>
                constructor.IsPrivate && !constructor.IsPublic && !constructor.IsAssembly
                && !constructor.IsFamily && !constructor.IsFamilyOrAssembly));
        var matchingTypes = typeof(PermanentPolicy).Assembly.GetTypes()
            .Where(type => type.Name == "ApprovedPermanentPlan").ToArray();
        check("The assembly has exactly one ApprovedPermanentPlan type and only private constructors",
            matchingTypes.Length == 1 && matchingTypes[0] == planType
            && matchingTypes[0].GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
                .All(constructor => constructor.IsPrivate));
        check("ApprovedPermanentPlan no longer exposes IsConsumed",
            planType.GetProperty("IsConsumed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is null
            && planType.GetField("IsConsumed", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) is null);
        bool activatorRejected = false;
        try { Activator.CreateInstance(planType); }
        catch (MissingMethodException) { activatorRejected = true; }
        check("ApprovedPermanentPlan cannot be activated through a public constructor", activatorRejected);
        var privateConstructor = constructors
            .OrderByDescending(constructor => constructor.GetParameters().Length)
            .First();
        var constructorParameters = privateConstructor.GetParameters();
        object?[] ConstructorArguments(object? issuerToken)
        {
            var arguments = new object?[constructorParameters.Length];
            for (int i = 0; i < arguments.Length; i++)
            {
                arguments[i] = constructorParameters[i].ParameterType.IsValueType
                    ? Activator.CreateInstance(constructorParameters[i].ParameterType)
                    : null;
            }
            if (arguments.Length > 0) arguments[0] = issuerToken;
            return arguments;
        }
        bool nullTokenRejected = false;
        try { privateConstructor.Invoke(ConstructorArguments(null)); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { nullTokenRejected = true; }
        bool forgedTokenRejected = false;
        try { privateConstructor.Invoke(ConstructorArguments(new object())); }
        catch (TargetInvocationException e) when (e.InnerException is InvalidOperationException) { forgedTokenRejected = true; }
        check("ApprovedPermanentPlan private constructor rejects null and forged issuance tokens",
            constructorParameters.Length > 0
            && constructorParameters[0].ParameterType == typeof(object)
            && nullTokenRejected && forgedTokenRejected);

        var chrome = byKey["chrome"];
        var chromeTemplate = rules["chrome"].Templates[0];
        var candidate = CacheCandidate(chrome, chromeTemplate);
        var scope = DefaultScope;
        var intent = Intent(scope: scope, revision: 12);
        var plan = Approve(candidate, intent, "inventory-forgery")!;
        var forgedRule = rules["chrome"] with
        {
            Templates = [.. rules["chrome"].Templates, "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Evil"],
        };
        check("A forged PermanentRule copy cannot alter the approved plan's compiled rule",
            !ReferenceEquals(forgedRule, plan.Rule)
            && !plan.Rule.Templates.Contains("%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Evil")
            && plan.Rule.Templates.SequenceEqual(rules["chrome"].Templates));

        check("Approve refuses forged selection boundaries",
            Approve(
                CacheCandidate(chrome, "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Evil"),
                intent, "inventory-forgery") is null
            && Approve(
                CacheCandidate(chrome, chromeTemplate,
                    segments: ["Google", "Chrome", "User Data", "Default", "Evil"]),
                intent, "inventory-forgery") is null
            && Approve(
                CacheCandidate(chrome, chromeTemplate, segments: ["Google", "Chrome", "Evil"]),
                intent, "inventory-forgery") is null
            && Approve(
                new PermanentCandidate(PermanentSource.Unknown, "chrome", PermanentSection.AppCaches,
                    "safe", "folder", chromeTemplate, SegmentsFor(chromeTemplate)),
                intent, "inventory-forgery") is null);
    }

    private static void CheckImmutableArrayTampering(
        Action<string, bool> check,
        IReadOnlyDictionary<string, CatalogEntry> byKey,
        IReadOnlyDictionary<string, PermanentRule> rules,
        IReadOnlyDictionary<string, DevGlobalCacheRule> devSpecs,
        IReadOnlyList<CatalogEntry> catalog)
    {
        const string documentsTemplate = "%USERPROFILE%\\Documents";
        const string documentsSegment = "Documents";

        var chrome = byKey["chrome"];
        var chromeRule = rules["chrome"];
        var chromeTemplate = chromeRule.Templates[0];
        var originalChromeTemplates = chromeRule.Templates.ToArray();
        var candidate = CacheCandidate(chrome, chromeTemplate);
        var targetPath = ExpectedTargetPath(candidate.Template, candidate.RelativeSegments);
        var targetRoot = Path.GetPathRoot(targetPath)!;
        var otherRoot = OtherRoots[0];
        var thirdRoot = OtherRoots[1];
        var documentsCandidate = CacheCandidate(chrome, documentsTemplate);
        var intent = Intent(scope: new PathScope([targetRoot, otherRoot], [KeepPath]), revision: 31);

        check("Baseline Documents template is denied for chrome",
            IsDenied(PermanentPolicy.Evaluate(documentsCandidate, Intent()),
                PermanentDenyReason.TemplateNotAllowed)
            && Approve(documentsCandidate, intent, "inventory-tamper") is null);

        var publicCacheRules = PermanentPolicy.CacheRules;
        var publicChromeRule = publicCacheRules.First(rule => rule.Id == "chrome");
        var publicChromeTemplates = ImmutableCollectionsMarshal.AsArray(publicChromeRule.Templates);
        var publicCacheRuleArray = ImmutableCollectionsMarshal.AsArray(publicCacheRules);
        bool tamperedPublicChromeTemplates = false;
        if (publicChromeTemplates is not null)
        {
            int index = Array.IndexOf(publicChromeTemplates, chromeTemplate);
            if (index >= 0)
            {
                publicChromeTemplates[index] = documentsTemplate;
                tamperedPublicChromeTemplates = true;
            }
        }
        var forgedChromeRule = new PermanentRule(PermanentSource.CacheCatalog, "chrome",
            PermanentSection.AppCaches, "folder",
            ImmutableCollectionsMarshal.AsImmutableArray(new[] { documentsTemplate }),
            ImmutableArray<string>.Empty, false, false);
        int publicChromeIndex = -1;
        if (publicCacheRuleArray is not null)
        {
            for (int i = 0; i < publicCacheRuleArray.Length; i++)
            {
                if (publicCacheRuleArray[i].Id != "chrome") continue;
                publicChromeIndex = i;
                publicCacheRuleArray[i] = forgedChromeRule;
                break;
            }
        }
        var tamperedChromeCatalog = catalog
            .Select(entry => entry.Key == "chrome"
                ? CloneEntry(entry, paths: entry.Paths
                    .Select(path => string.Equals(path, chromeTemplate, StringComparison.Ordinal)
                        ? documentsTemplate
                        : path)
                    .ToArray())
                : entry)
            .ToList();
        check("Tampering public CacheRules templates and arrays cannot poison trusted approvals",
            tamperedPublicChromeTemplates && publicChromeIndex >= 0
            && IsDenied(PermanentPolicy.Evaluate(documentsCandidate, Intent()),
                PermanentDenyReason.TemplateNotAllowed)
            && IsDenied(PermanentPolicy.Evaluate(documentsCandidate, Intent(), tamperedChromeCatalog),
                PermanentDenyReason.CatalogDrift)
            && Approve(documentsCandidate, intent, "inventory-chrome-tamper") is null
            && PermanentPolicy.Evaluate(candidate, intent).Allowed
            && PermanentPolicy.CacheRules.First(rule => rule.Id == "chrome").Templates
                .SequenceEqual(originalChromeTemplates));

        var devIntent = Intent(origin: CleanupOrigin.InteractiveDevTools,
            scope: new PathScope([targetRoot, otherRoot], [KeepPath]), revision: 32);
        var npmRule = PermanentPolicy.DevRules.First(rule => rule.Id == "dev-npm");
        var originalNpmTemplates = npmRule.Templates.ToArray();
        var originalNpmPaths = devSpecs["dev-npm"].Paths.ToArray();
        var npmTemplate = npmRule.Templates[0];
        var publicDevRules = PermanentPolicy.DevRules;
        var publicNpmRule = publicDevRules.First(rule => rule.Id == "dev-npm");
        var publicNpmTemplates = ImmutableCollectionsMarshal.AsArray(publicNpmRule.Templates);
        bool tamperedPublicNpmTemplates = false;
        if (publicNpmTemplates is not null)
        {
            int index = Array.IndexOf(publicNpmTemplates, npmTemplate);
            if (index >= 0)
            {
                publicNpmTemplates[index] = documentsTemplate;
                tamperedPublicNpmTemplates = true;
            }
        }
        var publicDevSpecs = DevCatalogRules.GlobalCaches;
        var publicNpmSpec = publicDevSpecs.First(spec => spec.Id == "dev-npm");
        var publicNpmPaths = ImmutableCollectionsMarshal.AsArray(publicNpmSpec.Paths);
        bool tamperedPublicNpmPaths = false;
        if (publicNpmPaths is not null)
        {
            int index = Array.IndexOf(publicNpmPaths, npmTemplate);
            if (index >= 0)
            {
                publicNpmPaths[index] = documentsTemplate;
                tamperedPublicNpmPaths = true;
            }
        }
        var forgedNpmPaths = originalNpmTemplates
            .Select(template => string.Equals(template, npmTemplate, StringComparison.Ordinal)
                ? documentsTemplate
                : template)
            .ToArray();
        var forgedNpmSpec = new DevGlobalCacheRule("dev-npm", publicNpmSpec.TitleFr, publicNpmSpec.TitleEn,
            publicNpmSpec.Icon, publicNpmSpec.Level, publicNpmSpec.ExplainFr, publicNpmSpec.ExplainEn,
            ImmutableCollectionsMarshal.AsImmutableArray(forgedNpmPaths));
        var publicDevSpecArray = ImmutableCollectionsMarshal.AsArray(publicDevSpecs);
        int publicNpmSpecIndex = -1;
        if (publicDevSpecArray is not null)
        {
            for (int i = 0; i < publicDevSpecArray.Length; i++)
            {
                if (publicDevSpecArray[i].Id != "dev-npm") continue;
                publicNpmSpecIndex = i;
                publicDevSpecArray[i] = forgedNpmSpec;
                break;
            }
        }
        var documentsNpmCandidate = DevCandidate(forgedNpmSpec, documentsTemplate,
            segments: [documentsSegment]);
        check("Tampering public DevRules templates and DevCatalogRules paths cannot poison trusted approvals",
            tamperedPublicNpmTemplates && tamperedPublicNpmPaths && publicNpmSpecIndex >= 0
            && IsDenied(PermanentPolicy.Evaluate(documentsNpmCandidate, devIntent),
                PermanentDenyReason.TemplateNotAllowed)
            && Approve(documentsNpmCandidate, devIntent, "inventory-dev-tamper") is null
            && PermanentPolicy.Evaluate(DevCandidate(publicNpmSpec, npmTemplate), devIntent).Allowed
            && PermanentPolicy.DevRules.First(rule => rule.Id == "dev-npm").Templates
                .SequenceEqual(originalNpmTemplates)
            && DevCatalogRules.GlobalCaches.First(spec => spec.Id == "dev-npm").Paths
                .SequenceEqual(originalNpmPaths));

        var scopeAttackIntent = Intent(scope: new PathScope([targetRoot, otherRoot], [KeepPath]), revision: 33);
        var scopeAttackPlan = Approve(candidate, scopeAttackIntent, "inventory-scope-tamper")!;
        var publicScopeRoots = scopeAttackPlan.ScopeRoots;
        var publicScopeRootsArray = ImmutableCollectionsMarshal.AsArray(publicScopeRoots);
        bool tamperedScopeRoots = false;
        if (publicScopeRootsArray is not null)
        {
            int index = Array.FindIndex(publicScopeRootsArray,
                root => string.Equals(root, otherRoot, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                publicScopeRootsArray[index] = thirdRoot;
                tamperedScopeRoots = true;
            }
        }
        var unlockedScope = new PathScope([targetRoot, thirdRoot], [KeepPath]);
        check("Mutating public plan ScopeRoots cannot authorize consuming with a different scope",
            tamperedScopeRoots
            && scopeAttackPlan.ScopeRoots.SequenceEqual(new[] { targetRoot, otherRoot })
            && !scopeAttackPlan.TryConsume(33, unlockedScope, PermanentPolicy.CategoryVersion, EdgeIdleState.Idle,
                PermanentPolicy.ComputeSelectionFingerprint(candidate),
                PermanentPolicy.ComputeExclusionFingerprint(unlockedScope.Excluded),
                "inventory-scope-tamper"));

        var copiesIntent = Intent(scope: new PathScope([targetRoot, otherRoot], [KeepPath]), revision: 34);
        var copiesPlan = Approve(candidate, copiesIntent, "inventory-copies-tamper")!;
        var publicRuleCopy = copiesPlan.Rule;
        var publicRuleTemplates = ImmutableCollectionsMarshal.AsArray(publicRuleCopy.Templates);
        bool tamperedRuleCopy = publicRuleTemplates is not null && publicRuleTemplates.Length > 1;
        if (tamperedRuleCopy)
            publicRuleTemplates![publicRuleTemplates.Length - 1] = documentsTemplate;
        var publicSegmentsCopy = ImmutableCollectionsMarshal.AsArray(copiesPlan.RelativeSegments);
        bool tamperedSegmentsCopy = publicSegmentsCopy is not null && publicSegmentsCopy.Length > 0;
        if (tamperedSegmentsCopy)
            publicSegmentsCopy![0] = "Tampered";
        var publicExclusionsCopy = ImmutableCollectionsMarshal.AsArray(copiesPlan.ScopeExclusions);
        bool tamperedExclusionsCopy = publicExclusionsCopy is not null && publicExclusionsCopy.Length > 0;
        if (tamperedExclusionsCopy)
            publicExclusionsCopy![0] = Path.Combine(LocalRoot, "Other");
        check("Mutating public plan copies cannot alter trusted rule, segments, exclusions or consumption",
            tamperedRuleCopy && tamperedSegmentsCopy && tamperedExclusionsCopy
            && copiesPlan.Rule.Templates.SequenceEqual(originalChromeTemplates)
            && copiesPlan.RelativeSegments.SequenceEqual(candidate.RelativeSegments)
            && copiesPlan.ScopeExclusions.SequenceEqual(new[] { KeepPath })
            && Consume(copiesPlan, candidate, 34, new PathScope([targetRoot, otherRoot], [KeepPath]),
                PermanentPolicy.CategoryVersion));
    }

    private static PermanentPolicy.ApprovedPermanentPlan? Approve(
        PermanentCandidate candidate, PermanentIntent intent, string inventoryFingerprint) =>
        PermanentPolicy.Approve(candidate, intent,
            PermanentPolicy.ComputeSelectionFingerprint(candidate), inventoryFingerprint);

    private static bool Consume(
        PermanentPolicy.ApprovedPermanentPlan plan, PermanentCandidate candidate,
        long revision, PathScope? scope, int categoryVersion, EdgeIdleState edge = EdgeIdleState.Idle,
        string? inventoryFingerprint = null) =>
        plan.TryConsume(revision, scope, categoryVersion, edge,
            PermanentPolicy.ComputeSelectionFingerprint(candidate),
            scope is null ? null : PermanentPolicy.ComputeExclusionFingerprint(scope.Excluded),
            inventoryFingerprint ?? plan.InventoryFingerprint);

    private static string ExpectedTargetPath(string template, IEnumerable<string> segments)
    {
        var parts = template.Split('\\');
        var root = Environment.GetEnvironmentVariable(parts[0][1..^1])
            ?? throw new InvalidOperationException($"Missing environment variable for {parts[0]}");
        var combined = root;
        foreach (var segment in segments) combined = Path.Combine(combined, segment);
        return PathScope.Normalize(combined)
            ?? throw new InvalidOperationException($"Invalid target path for {template}");
    }

    private static IReadOnlyList<CatalogEntry> LoadCatalog()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "windows-cache-catalog.json");
        return PermanentPolicy.ParseCatalog(File.ReadAllText(path));
    }

    private static PermanentIntent Intent(
        CleanupOrigin origin = CleanupOrigin.InteractiveAppCaches,
        CleanupMode mode = CleanupMode.Safe,
        long revision = 1,
        PathScope? scope = null,
        int? categoryVersion = null,
        EdgeIdleState edge = EdgeIdleState.Idle) =>
        new(origin, mode, revision, scope ?? DefaultScope,
            categoryVersion ?? PermanentPolicy.CategoryVersion, edge);

    private static PermanentCandidate CacheCandidate(
        CatalogEntry entry, string template,
        PermanentSection section = PermanentSection.AppCaches,
        string? rawTag = null, string? rawMode = null,
        IReadOnlyList<string>? segments = null, string? id = null) =>
        new(PermanentSource.CacheCatalog, id ?? entry.Key, section,
            rawTag ?? entry.Tag, rawMode ?? entry.Mode, template,
            segments ?? SegmentsFor(template));

    private static PermanentCandidate DevCandidate(
        DevGlobalCacheRule spec, string template,
        PermanentSection section = PermanentSection.DevGlobalCache,
        string? rawTag = null, string rawMode = "folder",
        IReadOnlyList<string>? segments = null, string? id = null) =>
        new(PermanentSource.DevCatalog, id ?? spec.Id, section,
            rawTag ?? TagOf(spec.Level), rawMode, template,
            segments ?? SegmentsFor(template));

    private static IReadOnlyList<string> SegmentsFor(string template)
    {
        var parts = template.Split('\\');
        var segments = new List<string>();
        for (int i = 1; i < parts.Length; i++)
        {
            var part = parts[i];
            segments.Add(part.Contains('*') ? part.Replace("*", "sample" + i) : part);
        }
        return segments;
    }

    private static bool IsLockedTemplate(string template)
    {
        var parts = template.Split('\\');
        if (parts.Length < 2 || parts[0].Length <= 2 || parts[0][0] != '%' || parts[0][^1] != '%') return false;
        for (int i = 1; i < parts.Length; i++)
        {
            var segment = parts[i];
            if (string.IsNullOrWhiteSpace(segment) || segment is "." or "..") return false;
            if (segment.Contains('/') || segment.Contains('?') || segment.Contains(':')) return false;
        }
        return true;
    }

    private static CatalogEntry CloneEntry(
        CatalogEntry source, string? key = null, string? tag = null, string? mode = null,
        string[]? paths = null, bool? manualOnly = null, bool? needsAdmin = null) => new()
    {
        Key = key ?? source.Key,
        Tag = tag ?? source.Tag,
        Mode = mode ?? source.Mode,
        Paths = paths is null ? [.. source.Paths] : [.. paths],
        ManualOnly = manualOnly ?? source.ManualOnly,
        NeedsAdmin = needsAdmin ?? source.NeedsAdmin,
        Kind = source.Kind,
    };

    private static bool IsDenied(PermanentDecision decision, PermanentDenyReason reason) =>
        !decision.Allowed && decision.Disposition == CleanupDisposition.Deny
        && decision.Rule is null && decision.Reason == reason
        && !string.IsNullOrWhiteSpace(decision.Detail);

    private static string TagOf(SafetyLevel level) => level switch
    {
        SafetyLevel.Safe => "safe",
        SafetyLevel.Medium => "medium",
        _ => "unknown",
    };
}
