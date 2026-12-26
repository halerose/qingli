using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using PurgeWin.Models;

namespace PurgeWin.Services;

public enum PermanentDenyReason
{
    None,
    InvalidIntent,
    OriginNotInteractive,
    ModeNotSafe,
    CategoryVersionMismatch,
    UnknownSource,
    SectionNotEligible,
    UnknownId,
    DuplicateId,
    ForgedTag,
    TagNotSafe,
    ManualOnly,
    NeedsAdmin,
    UnknownMode,
    ModeMismatch,
    ForbiddenId,
    CatalogDrift,
    InvalidTemplate,
    TemplateNotAllowed,
    ExcludedSubpath,
    InvalidRelativePath,
    RelativePathMismatch,
    EdgeRunning,
    EdgeUnknown,
}

public sealed class PermanentCandidate
{
    public PermanentSource Source { get; }
    public string Id { get; }
    public PermanentSection Section { get; }
    public string RawTag { get; }
    public string RawMode { get; }
    public string Template { get; }
    public ImmutableArray<string> RelativeSegments { get; }

    public PermanentCandidate(
        PermanentSource source, string id, PermanentSection section,
        string rawTag, string rawMode, string template, IEnumerable<string> relativeSegments)
    {
        Source = source;
        Id = id ?? "";
        Section = section;
        RawTag = rawTag ?? "";
        RawMode = rawMode ?? "";
        Template = template ?? "";
        RelativeSegments = (relativeSegments ?? []).ToImmutableArray();
    }
}

public sealed record PermanentIntent(
    CleanupOrigin Origin,
    CleanupMode Mode,
    long ModeRevision,
    PathScope? Scope,
    int CategoryVersion,
    EdgeIdleState EdgeIdleState = EdgeIdleState.Unknown);

public sealed record PermanentRule(
    PermanentSource Source,
    string Id,
    PermanentSection Section,
    string RawMode,
    ImmutableArray<string> Templates,
    ImmutableArray<string> ExcludedTemplates,
    bool RequiresEdgeIdle,
    bool SkipHardLinks);

public sealed record PermanentDecision(
    bool Allowed,
    CleanupDisposition Disposition,
    PermanentRule? Rule,
    PermanentDenyReason Reason,
    string Detail)
{
    public static PermanentDecision Allow(PermanentRule rule) =>
        new(true, CleanupDisposition.PermanentDelete, rule, PermanentDenyReason.None, "");

    public static PermanentDecision Deny(PermanentDenyReason reason, string detail) =>
        new(false, CleanupDisposition.Deny, null, reason, detail);
}

/// Single-use authorization for one permanent deletion. Constructed only by
/// PermanentPolicy.Approve; binds the pre-confirmation inventory fingerprint,
/// scope, exclusion snapshot, category version and mode revision.
public sealed class ApprovedPermanentPlan
{
    private int _consumed;

    internal ApprovedPermanentPlan(
        PermanentRule rule, string inventoryFingerprint, PathScope scope,
        string exclusionFingerprint, int categoryVersion, long modeRevision)
    {
        Rule = rule;
        InventoryFingerprint = inventoryFingerprint;
        Scope = scope;
        ExclusionFingerprint = exclusionFingerprint;
        CategoryVersion = categoryVersion;
        ModeRevision = modeRevision;
    }

    public PermanentRule Rule { get; }
    public string InventoryFingerprint { get; }
    public PathScope Scope { get; }
    public string ExclusionFingerprint { get; }
    public int CategoryVersion { get; }
    public long ModeRevision { get; }
    public bool IsConsumed => Volatile.Read(ref _consumed) != 0;

    public bool TryConsume(long currentModeRevision, PathScope? currentScope, int currentCategoryVersion)
    {
        if (Interlocked.CompareExchange(ref _consumed, 1, 0) != 0) return false;
        if (currentScope is null) return false;
        if (currentModeRevision != ModeRevision) return false;
        if (currentCategoryVersion != CategoryVersion) return false;
        if (!PermanentPolicy.ScopeMatches(Scope, currentScope)) return false;
        var currentFingerprint = PermanentPolicy.ComputeExclusionFingerprint(currentScope.Excluded);
        return string.Equals(currentFingerprint, ExclusionFingerprint, StringComparison.Ordinal);
    }
}

/// Pure permanent-deletion policy. The compiled allowlist is the positive
/// truth: every cache rule locks source + id + raw mode + path templates and
/// is intersected with the shipped JSON catalog (or DevCatalogRules for dev
/// tools) at evaluation time. Anything unlisted, drifted, forged or unknown
/// fails closed.
public static class PermanentPolicy
{
    public const int CategoryVersion = 1;

    private const string FolderMode = "folder";
    private const string ContentsMode = "contents";

    public static IReadOnlyList<PermanentRule> CacheRules { get; } =
    [
        Cache("chrome",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Cache",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\Code Cache",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\*\\GPUCache",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\ShaderCache",
            "%LOCALAPPDATA%\\Google\\Chrome\\User Data\\GrShaderCache"),
        Cache("brave",
            "%LOCALAPPDATA%\\BraveSoftware\\Brave-Browser\\User Data\\*\\Cache",
            "%LOCALAPPDATA%\\BraveSoftware\\Brave-Browser\\User Data\\*\\Code Cache",
            "%LOCALAPPDATA%\\BraveSoftware\\Brave-Browser\\User Data\\*\\GPUCache"),
        Cache("opera",
            "%LOCALAPPDATA%\\Opera Software\\Opera Stable\\Cache",
            "%LOCALAPPDATA%\\Opera Software\\Opera Stable\\Code Cache",
            "%LOCALAPPDATA%\\Opera Software\\Opera Stable\\GPUCache",
            "%LOCALAPPDATA%\\Opera Software\\Opera GX Stable\\Cache",
            "%LOCALAPPDATA%\\Opera Software\\Opera GX Stable\\Code Cache",
            "%LOCALAPPDATA%\\Opera Software\\Opera GX Stable\\GPUCache"),
        Cache("vivaldi",
            "%LOCALAPPDATA%\\Vivaldi\\User Data\\*\\Cache",
            "%LOCALAPPDATA%\\Vivaldi\\User Data\\*\\Code Cache",
            "%LOCALAPPDATA%\\Vivaldi\\User Data\\*\\GPUCache"),
        Cache("arc",
            "%LOCALAPPDATA%\\Packages\\TheBrowserCompany.Arc_*\\LocalCache\\Local\\Arc\\User Data\\*\\Cache",
            "%LOCALAPPDATA%\\Packages\\TheBrowserCompany.Arc_*\\LocalCache\\Local\\Arc\\User Data\\*\\Code Cache",
            "%LOCALAPPDATA%\\Packages\\TheBrowserCompany.Arc_*\\LocalCache\\Local\\Arc\\User Data\\*\\GPUCache"),
        Cache("zen",
            "%LOCALAPPDATA%\\zen\\Profiles\\*\\cache2",
            "%LOCALAPPDATA%\\zen\\Profiles\\*\\startupCache"),
        Cache("firefox",
            "%LOCALAPPDATA%\\Mozilla\\Firefox\\Profiles\\*\\cache2",
            "%LOCALAPPDATA%\\Mozilla\\Firefox\\Profiles\\*\\startupCache"),
        Cache("discord",
            "%APPDATA%\\discord\\Cache",
            "%APPDATA%\\discord\\Code Cache",
            "%APPDATA%\\discord\\GPUCache"),
        Cache("teams",
            "%APPDATA%\\Microsoft\\Teams\\Cache",
            "%APPDATA%\\Microsoft\\Teams\\Code Cache",
            "%APPDATA%\\Microsoft\\Teams\\GPUCache",
            "%LOCALAPPDATA%\\Packages\\MSTeams_8wekyb3d8bbwe\\LocalCache\\Microsoft\\MSTeams\\EBWebView\\Default\\Cache"),
        Cache("notion",
            "%APPDATA%\\Notion\\Cache",
            "%APPDATA%\\Notion\\Code Cache",
            "%APPDATA%\\Notion\\GPUCache"),
        Cache("figma",
            "%APPDATA%\\Figma\\DesktopProfile\\*\\Cache",
            "%APPDATA%\\Figma\\DesktopProfile\\*\\Code Cache",
            "%APPDATA%\\Figma\\DesktopProfile\\*\\GPUCache"),
        Cache("steam-htmlcache",
            "%LOCALAPPDATA%\\Steam\\htmlcache"),
        Cache("adobe-media-cache-files",
            "%APPDATA%\\Adobe\\Common\\Media Cache Files",
            "%APPDATA%\\Adobe\\Common\\Media Cache"),
        Cache("adobe-camera-raw",
            "%LOCALAPPDATA%\\Adobe\\CameraRaw\\Cache"),
        Cache("capcut",
            "%LOCALAPPDATA%\\CapCut\\User Data\\Cache"),
        Cache("canva",
            "%APPDATA%\\Canva\\Cache",
            "%APPDATA%\\Canva\\Code Cache",
            "%APPDATA%\\Canva\\GPUCache"),
        Cache("epic-games",
            "%LOCALAPPDATA%\\EpicGamesLauncher\\Saved\\webcache",
            "%LOCALAPPDATA%\\EpicGamesLauncher\\Saved\\webcache_4147",
            "%LOCALAPPDATA%\\EpicGamesLauncher\\Saved\\webcache_4430"),
        Cache("battlenet",
            "%LOCALAPPDATA%\\Battle.net\\BrowserCaches",
            "%LOCALAPPDATA%\\Battle.net\\Cache"),
        Cache("postman",
            "%APPDATA%\\Postman\\Cache",
            "%APPDATA%\\Postman\\Code Cache",
            "%APPDATA%\\Postman\\GPUCache"),
        Cache("insomnia",
            "%APPDATA%\\Insomnia\\Cache",
            "%APPDATA%\\Insomnia\\Code Cache",
            "%APPDATA%\\Insomnia\\GPUCache"),
        ConditionalCache("slack",
            ["%APPDATA%\\Slack\\Cache", "%APPDATA%\\Slack\\Code Cache", "%APPDATA%\\Slack\\GPUCache"],
            ["%APPDATA%\\Slack\\Service Worker\\CacheStorage"]),
        ConditionalCache("zoom",
            ["%APPDATA%\\Zoom\\data\\Cache"],
            ["%APPDATA%\\Zoom\\logs"]),
        ConditionalCache("edge",
            [
                "%LOCALAPPDATA%\\Microsoft\\Edge\\User Data\\*\\Cache",
                "%LOCALAPPDATA%\\Microsoft\\Edge\\User Data\\*\\Code Cache",
                "%LOCALAPPDATA%\\Microsoft\\Edge\\User Data\\*\\GPUCache",
                "%LOCALAPPDATA%\\Microsoft\\Edge\\User Data\\ShaderCache",
                "%LOCALAPPDATA%\\Microsoft\\Edge\\User Data\\GrShaderCache",
            ],
            [],
            requiresEdgeIdle: true),
    ];

    public static IReadOnlyList<PermanentRule> DevRules { get; } =
    [
        Dev("dev-npm", ["%LOCALAPPDATA%\\npm-cache", "%APPDATA%\\npm-cache"], []),
        Dev("dev-yarn", ["%LOCALAPPDATA%\\Yarn\\Cache"], []),
        Dev("dev-bun", ["%USERPROFILE%\\.bun\\install\\cache"], []),
        Dev("dev-pip", ["%LOCALAPPDATA%\\pip\\Cache"], []),
        Dev("dev-uv", ["%LOCALAPPDATA%\\uv\\cache"], []),
        Dev("dev-cargo", ["%USERPROFILE%\\.cargo\\registry\\cache"], []),
        Dev("dev-go", ["%LOCALAPPDATA%\\go-build"], []),
        Dev("dev-jetbrains", ["%LOCALAPPDATA%\\JetBrains\\*\\caches", "%LOCALAPPDATA%\\JetBrains\\*\\index"], []),
        Dev("dev-composer", ["%LOCALAPPDATA%\\Composer\\cache"], []),
        Dev("dev-nuget-http", ["%LOCALAPPDATA%\\NuGet\\v3-cache"], ["%LOCALAPPDATA%\\Temp\\NuGetScratch"]),
        Dev("dev-gradle", ["%USERPROFILE%\\.gradle\\caches"], ["%USERPROFILE%\\.gradle\\daemon"]),
        Dev("dev-vscode",
            ["%APPDATA%\\Code\\CachedData", "%APPDATA%\\Code\\Cache", "%APPDATA%\\Code\\GPUCache"],
            ["%APPDATA%\\Code\\CachedExtensionVSIXs"]),
        Dev("dev-cursor",
            ["%APPDATA%\\Cursor\\CachedData", "%APPDATA%\\Cursor\\Cache", "%APPDATA%\\Cursor\\GPUCache"],
            ["%APPDATA%\\Cursor\\CachedExtensionVSIXs"]),
    ];

    private static readonly Dictionary<(PermanentSource, string), PermanentRule> RulesById = BuildRuleIndex();

    private static readonly Dictionary<string, string> ForbiddenCacheDetails = new(StringComparer.Ordinal)
    {
        ["user-temp"] = "user-temp is safe but excluded from permanent deletion in this first version",
        ["inet-cache"] = "inet-cache is not in the compiled permanent allowlist",
        ["crash-dumps"] = "crash-dumps is not in the compiled permanent allowlist",
        ["wer-reports"] = "wer-reports is not in the compiled permanent allowlist",
        ["ubisoft"] = "ubisoft is not in the compiled permanent allowlist",
        ["telegram-temp"] = "telegram-temp is not in the compiled permanent allowlist",
        ["electron-updaters"] = "electron-updaters is not in the compiled permanent allowlist",
    };

    private static readonly Dictionary<string, string> ForbiddenDevDetails = new(StringComparer.Ordinal)
    {
        ["dev-pnpm"] = "dev-pnpm content-addressed store is not in the compiled permanent allowlist",
        ["dev-playwright"] = "dev-playwright browser binaries are not in the compiled permanent allowlist",
    };

    private static readonly Lazy<IReadOnlyList<CatalogEntry>> DefaultCatalog = new(LoadDefaultCatalog);

    public static PermanentDecision Evaluate(PermanentCandidate candidate, PermanentIntent intent) =>
        Evaluate(candidate, intent, DefaultCatalog.Value);

    public static PermanentDecision Evaluate(
        PermanentCandidate candidate, PermanentIntent intent, IReadOnlyList<CatalogEntry> catalogEntries)
    {
        if (candidate is null) return Deny(PermanentDenyReason.InvalidIntent, "candidate is missing");
        if (intent is null) return Deny(PermanentDenyReason.InvalidIntent, "intent is missing");
        if (!IsInteractiveOrigin(intent.Origin))
            return Deny(PermanentDenyReason.OriginNotInteractive,
                $"origin '{intent.Origin}' cannot authorize permanent deletion");
        if (intent.Mode != CleanupMode.Safe)
            return Deny(PermanentDenyReason.ModeNotSafe,
                $"cleanup mode '{intent.Mode}' cannot authorize permanent deletion");
        if (intent.CategoryVersion != CategoryVersion)
            return Deny(PermanentDenyReason.CategoryVersionMismatch,
                $"category version {intent.CategoryVersion} does not match locked version {CategoryVersion}");
        if (intent.Scope is null)
            return Deny(PermanentDenyReason.InvalidIntent, "scope is missing");

        return candidate.Source switch
        {
            PermanentSource.CacheCatalog => EvaluateCache(candidate, intent, catalogEntries ?? []),
            PermanentSource.DevCatalog => EvaluateDev(candidate, intent),
            _ => Deny(PermanentDenyReason.UnknownSource, $"unknown candidate source '{candidate.Source}'"),
        };
    }

    /// Creates a single-use plan only when the candidate and intent pass the
    /// full permanent policy. The inventory fingerprint must be captured
    /// before the user confirms permanent deletion.
    public static ApprovedPermanentPlan? Approve(
        PermanentCandidate candidate, PermanentIntent intent, string inventoryFingerprint)
    {
        if (candidate is null || intent is null || string.IsNullOrWhiteSpace(inventoryFingerprint)) return null;
        if (intent.Scope is null) return null;
        var decision = Evaluate(candidate, intent);
        if (!decision.Allowed || decision.Rule is null) return null;
        return new ApprovedPermanentPlan(
            decision.Rule,
            inventoryFingerprint,
            intent.Scope,
            ComputeExclusionFingerprint(intent.Scope.Excluded),
            intent.CategoryVersion,
            intent.ModeRevision);
    }

    public static string ComputeExclusionFingerprint(IEnumerable<string> excluded)
    {
        var normalized = (excluded ?? [])
            .Select(PathScope.Normalize)
            .Where(path => path is not null)
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => path.ToUpperInvariant())
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n", normalized)));
        return Convert.ToHexString(hash);
    }

    internal static bool ScopeMatches(PathScope bound, PathScope current)
    {
        if (bound.Roots.Count != current.Roots.Count) return false;
        var roots = new HashSet<string>(bound.Roots, StringComparer.OrdinalIgnoreCase);
        return current.Roots.All(roots.Contains);
    }

    public static IReadOnlyList<CatalogEntry> ParseCatalog(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<CatalogEntry>>(json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static PermanentDecision EvaluateCache(
        PermanentCandidate candidate, PermanentIntent intent, IReadOnlyList<CatalogEntry> catalogEntries)
    {
        if (candidate.Section != PermanentSection.AppCaches)
            return Deny(PermanentDenyReason.SectionNotEligible,
                $"section '{candidate.Section}' is not eligible for '{candidate.Source}'");

        var id = candidate.Id;
        if (string.IsNullOrWhiteSpace(id))
            return Deny(PermanentDenyReason.UnknownId, "catalog key is empty");

        CatalogEntry? entry = null;
        int matches = 0;
        foreach (var item in catalogEntries)
        {
            if (!string.Equals(item.Key, id, StringComparison.Ordinal)) continue;
            matches++;
            entry = item;
        }
        if (matches == 0)
            return Deny(PermanentDenyReason.UnknownId, $"catalog key '{id}' is not in the shipped catalog");
        if (matches > 1)
            return Deny(PermanentDenyReason.DuplicateId, $"catalog key '{id}' appears {matches} times in the shipped catalog");

        var rawTag = entry!.Tag ?? "";
        if (!string.Equals(candidate.RawTag, rawTag, StringComparison.Ordinal))
            return Deny(PermanentDenyReason.ForgedTag,
                $"candidate tag '{candidate.RawTag}' does not match catalog tag '{rawTag}' for '{id}'");
        if (!string.Equals(rawTag, "safe", StringComparison.Ordinal))
            return Deny(PermanentDenyReason.TagNotSafe,
                $"catalog entry '{id}' is tagged '{rawTag}' and is not eligible for permanent deletion");
        if (entry.ManualOnly)
            return Deny(PermanentDenyReason.ManualOnly, $"catalog entry '{id}' is manual-only");
        if (entry.NeedsAdmin)
            return Deny(PermanentDenyReason.NeedsAdmin, $"catalog entry '{id}' requires administrator rights");

        var rawMode = entry.Mode ?? "";
        if (!IsKnownMode(rawMode))
            return Deny(PermanentDenyReason.UnknownMode, $"catalog entry '{id}' has unknown mode '{rawMode}'");
        if (!IsKnownMode(candidate.RawMode))
            return Deny(PermanentDenyReason.UnknownMode, $"candidate mode '{candidate.RawMode}' is unknown for '{id}'");
        if (!string.Equals(candidate.RawMode, rawMode, StringComparison.Ordinal))
            return Deny(PermanentDenyReason.ModeMismatch,
                $"candidate mode '{candidate.RawMode}' does not match catalog mode '{rawMode}' for '{id}'");

        if (!RulesById.TryGetValue((PermanentSource.CacheCatalog, id), out var rule))
            return Deny(PermanentDenyReason.ForbiddenId, ForbiddenCacheDetail(id));

        if (!string.Equals(rule.RawMode, rawMode, StringComparison.Ordinal))
            return Deny(PermanentDenyReason.CatalogDrift,
                $"catalog mode '{rawMode}' for '{id}' drifted from the locked rule");

        if (!TemplateSetMatches(entry.Paths, rule))
            return Deny(PermanentDenyReason.CatalogDrift,
                $"catalog paths for '{id}' drifted from the locked permanent rule");

        if (rule.RequiresEdgeIdle)
        {
            if (intent.EdgeIdleState == EdgeIdleState.Running)
                return Deny(PermanentDenyReason.EdgeRunning,
                    "Microsoft Edge is running; permanent deletion of Edge cache is denied");
            if (intent.EdgeIdleState != EdgeIdleState.Idle)
                return Deny(PermanentDenyReason.EdgeUnknown,
                    $"Microsoft Edge idle state '{intent.EdgeIdleState}' is unknown; permanent deletion is denied");
        }

        return EvaluateTemplateAndSegments(candidate, rule);
    }

    private static PermanentDecision EvaluateDev(PermanentCandidate candidate, PermanentIntent intent)
    {
        if (candidate.Section != PermanentSection.DevGlobalCache)
            return Deny(PermanentDenyReason.SectionNotEligible,
                $"section '{candidate.Section}' is not eligible for permanent deletion; only global dev caches are allowlisted");

        var id = candidate.Id;
        if (string.IsNullOrWhiteSpace(id))
            return Deny(PermanentDenyReason.UnknownId, "dev rule id is empty");

        DevGlobalCacheRule? spec = null;
        int matches = 0;
        foreach (var item in DevCatalogRules.GlobalCaches)
        {
            if (!string.Equals(item.Id, id, StringComparison.Ordinal)) continue;
            matches++;
            spec = item;
        }
        if (matches == 0)
            return Deny(PermanentDenyReason.UnknownId, $"dev id '{id}' is not a global dev cache rule");
        if (matches > 1)
            return Deny(PermanentDenyReason.DuplicateId, $"dev id '{id}' appears {matches} times in DevCatalogRules");

        var expectedTag = TagOf(spec!.Level);
        if (!string.Equals(candidate.RawTag, expectedTag, StringComparison.Ordinal))
            return Deny(PermanentDenyReason.ForgedTag,
                $"candidate tag '{candidate.RawTag}' does not match dev catalog tag '{expectedTag}' for '{id}'");
        if (spec.Level != SafetyLevel.Safe)
            return Deny(PermanentDenyReason.TagNotSafe,
                $"dev entry '{id}' is ranked '{expectedTag}' and is not eligible for permanent deletion");

        if (!IsKnownMode(candidate.RawMode))
            return Deny(PermanentDenyReason.UnknownMode, $"candidate mode '{candidate.RawMode}' is unknown for '{id}'");
        if (!string.Equals(candidate.RawMode, FolderMode, StringComparison.Ordinal))
            return Deny(PermanentDenyReason.ModeMismatch,
                $"dev entry '{id}' must use folder mode, not '{candidate.RawMode}'");

        if (!RulesById.TryGetValue((PermanentSource.DevCatalog, id), out var rule))
            return Deny(PermanentDenyReason.ForbiddenId, ForbiddenDevDetail(id));

        if (!TemplateSetMatches(spec.Paths, rule))
            return Deny(PermanentDenyReason.CatalogDrift,
                $"dev catalog paths for '{id}' drifted from the locked permanent rule");

        return EvaluateTemplateAndSegments(candidate, rule);
    }

    private static PermanentDecision EvaluateTemplateAndSegments(PermanentCandidate candidate, PermanentRule rule)
    {
        var template = candidate.Template;
        if (string.IsNullOrWhiteSpace(template))
            return Deny(PermanentDenyReason.InvalidTemplate, $"candidate template is empty for '{rule.Id}'");
        if (rule.ExcludedTemplates.Contains(template, StringComparer.Ordinal))
            return Deny(PermanentDenyReason.ExcludedSubpath,
                $"{rule.Id}: template '{template}' is explicitly excluded from permanent deletion");
        if (!rule.Templates.Contains(template, StringComparer.Ordinal))
            return Deny(PermanentDenyReason.TemplateNotAllowed,
                $"{rule.Id}: template '{template}' is not in the locked permanent allowlist");
        if (!TryParseTemplate(template, out var templateSegments))
            return Deny(PermanentDenyReason.InvalidTemplate, $"{rule.Id}: template '{template}' is invalid");

        if (!ValidateRelativeSegments(candidate.RelativeSegments, out var segmentError))
            return Deny(PermanentDenyReason.InvalidRelativePath, $"{rule.Id}: {segmentError}");

        foreach (var excluded in rule.ExcludedTemplates)
        {
            if (TryParseTemplate(excluded, out var excludedSegments) &&
                MatchesSegments(excludedSegments, candidate.RelativeSegments))
                return Deny(PermanentDenyReason.ExcludedSubpath,
                    $"{rule.Id}: path '{string.Join("\\", candidate.RelativeSegments)}' is explicitly excluded from permanent deletion");
        }

        if (candidate.RelativeSegments.Length != templateSegments.Length ||
            !MatchesSegments(templateSegments, candidate.RelativeSegments))
            return Deny(PermanentDenyReason.RelativePathMismatch,
                $"{rule.Id}: relative segments do not match the locked template '{template}'");

        return PermanentDecision.Allow(rule);
    }

    private static bool ValidateRelativeSegments(ImmutableArray<string> segments, out string error)
    {
        error = "";
        if (segments.IsDefaultOrEmpty)
        {
            error = "relative path is empty";
            return false;
        }
        foreach (var segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment))
            {
                error = "relative path contains an empty segment";
                return false;
            }
            if (segment is "." or "..")
            {
                error = $"relative path contains '{segment}'";
                return false;
            }
            if (segment.Contains('\\') || segment.Contains('/'))
            {
                error = "relative path segment contains a directory separator";
                return false;
            }
            if (segment.Contains('*') || segment.Contains('?'))
            {
                error = "relative path segment contains a wildcard";
                return false;
            }
            if (segment.Contains(':'))
            {
                error = "relative path segment contains a drive or stream separator";
                return false;
            }
            if (segment.Length != segment.Trim().Length || segment.Any(char.IsControl))
            {
                error = "relative path segment contains surrounding whitespace or control characters";
                return false;
            }
        }
        return true;
    }

    private static bool TryParseTemplate(string template, out string[] segments)
    {
        segments = [];
        if (string.IsNullOrWhiteSpace(template)) return false;
        var parts = template.Split('\\');
        if (parts.Length < 2 || !IsEnvironmentRoot(parts[0])) return false;
        segments = parts[1..];
        foreach (var segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment) || segment is "." or ".." ||
                segment.Contains('/') || segment.Length != segment.Trim().Length)
                return false;
        }
        return true;
    }

    private static bool IsEnvironmentRoot(string segment)
    {
        if (segment.Length <= 2 || segment[0] != '%' || segment[^1] != '%') return false;
        for (int i = 1; i < segment.Length - 1; i++)
            if (!char.IsAsciiLetterOrDigit(segment[i]) && segment[i] != '_') return false;
        return true;
    }

    private static bool MatchesSegments(string[] templateSegments, ImmutableArray<string> concreteSegments)
    {
        if (templateSegments.Length != concreteSegments.Length) return false;
        for (int i = 0; i < templateSegments.Length; i++)
            if (!SegmentMatches(templateSegments[i], concreteSegments[i])) return false;
        return true;
    }

    private static bool SegmentMatches(string pattern, string value)
    {
        if (value is null) return false;
        if (!pattern.Contains('*'))
            return string.Equals(pattern, value, StringComparison.OrdinalIgnoreCase);
        int p = 0, v = 0, star = -1, mark = 0;
        while (v < value.Length)
        {
            if (p < pattern.Length && pattern[p] != '*' &&
                char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(value[v]))
            {
                p++;
                v++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = v;
            }
            else if (star >= 0)
            {
                p = star + 1;
                v = ++mark;
            }
            else return false;
        }
        while (p < pattern.Length && pattern[p] == '*') p++;
        return p == pattern.Length;
    }

    private static bool TemplateSetMatches(IReadOnlyList<string> rawPaths, PermanentRule rule)
    {
        var expected = new HashSet<string>(rule.Templates, StringComparer.Ordinal);
        foreach (var excluded in rule.ExcludedTemplates) expected.Add(excluded);
        if (rawPaths.Count != expected.Count) return false;
        var actual = new HashSet<string>(rawPaths, StringComparer.Ordinal);
        return actual.SetEquals(expected);
    }

    private static bool IsKnownMode(string mode) => mode is FolderMode or ContentsMode;

    private static bool IsInteractiveOrigin(CleanupOrigin origin) => origin is
        CleanupOrigin.InteractiveCleanHome or CleanupOrigin.InteractiveAppCaches or CleanupOrigin.InteractiveDevTools;

    private static string TagOf(SafetyLevel level) => level switch
    {
        SafetyLevel.Safe => "safe",
        SafetyLevel.Medium => "medium",
        _ => "unknown",
    };

    private static string ForbiddenCacheDetail(string id) =>
        ForbiddenCacheDetails.TryGetValue(id, out var detail)
            ? detail
            : $"catalog entry '{id}' is not in the compiled permanent allowlist";

    private static string ForbiddenDevDetail(string id) =>
        ForbiddenDevDetails.TryGetValue(id, out var detail)
            ? detail
            : $"dev entry '{id}' is not in the compiled permanent allowlist";

    private static PermanentRule Cache(string id, params string[] templates) =>
        new(PermanentSource.CacheCatalog, id, PermanentSection.AppCaches, FolderMode,
            [.. templates], [], false, false);

    private static PermanentRule ConditionalCache(
        string id, string[] templates, string[] excluded, bool requiresEdgeIdle = false) =>
        new(PermanentSource.CacheCatalog, id, PermanentSection.AppCaches, FolderMode,
            [.. templates], [.. excluded], requiresEdgeIdle, false);

    private static PermanentRule Dev(string id, string[] templates, string[] excluded) =>
        new(PermanentSource.DevCatalog, id, PermanentSection.DevGlobalCache, FolderMode,
            [.. templates], [.. excluded], false, true);

    private static Dictionary<(PermanentSource, string), PermanentRule> BuildRuleIndex()
    {
        var index = new Dictionary<(PermanentSource, string), PermanentRule>();
        foreach (var rule in CacheRules.Concat(DevRules))
            index.Add((rule.Source, rule.Id), rule);
        return index;
    }

    private static IReadOnlyList<CatalogEntry> LoadDefaultCatalog()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "Resources", "windows-cache-catalog.json"),
            Path.Combine(AppContext.BaseDirectory, "windows-cache-catalog.json"),
        ];
        foreach (var path in candidates)
        {
            if (!File.Exists(path)) continue;
            try { return ParseCatalog(File.ReadAllText(path)); }
            catch (IOException) { return []; }
            catch (UnauthorizedAccessException) { return []; }
        }
        return [];
    }

    private static PermanentDecision Deny(PermanentDenyReason reason, string detail) =>
        PermanentDecision.Deny(reason, detail);
}
