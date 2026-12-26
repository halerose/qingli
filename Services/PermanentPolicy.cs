using System.Collections.Immutable;
using System.Runtime.InteropServices;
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
    EmptyScope,
    InvalidTargetPath,
    TargetOutOfScope,
    ExcludedTarget,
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

/// Pure permanent-deletion policy. The compiled allowlist is the positive
/// truth: every cache rule locks source + id + raw mode + path templates and
/// is intersected with the shipped JSON catalog (or DevCatalogRules for dev
/// tools) at evaluation time. Anything unlisted, drifted, forged or unknown
/// fails closed. Internal validation reads only private trusted string arrays;
/// every public property and method returns fresh copies so in-process
/// ImmutableCollectionsMarshal.AsArray tampering of published values cannot
/// poison the trusted allowlist or scope snapshots.
public static class PermanentPolicy
{
    public const int CategoryVersion = 1;

    private const string FolderMode = "folder";
    private const string ContentsMode = "contents";
    private static readonly object PlanIssuanceToken = new();

    /// <summary>
    /// Single-use authorization for one permanent deletion. In trusted code
    /// that respects normal .NET access controls, only PermanentPolicy.Approve
    /// can issue a plan. Same-process mechanisms that bypass access controls,
    /// such as non-public reflection or [UnsafeAccessor], are outside this
    /// trust boundary. The private constructor and TryConsume both check the
    /// issuance token. The plan binds the template, normalized target, relative
    /// segments, selection and inventory fingerprints, scope and exclusions,
    /// exclusion fingerprint, category version and mode revision. Public
    /// properties return fresh copies of the trusted snapshots.
    /// </summary>
    public sealed class ApprovedPermanentPlan
    {
        private static readonly object s_issuerToken = PlanIssuanceToken;

        private readonly object _issuerToken;
        private readonly TrustedRule _rule;
        private readonly string[] _relativeSegments;
        private readonly string[] _scopeRoots;
        private readonly string[] _scopeExclusions;
        private int _consumed;

        private ApprovedPermanentPlan(
            object? issuerToken,
            PermanentRule rule,
            string template,
            string[] relativeSegments,
            string targetPath,
            string selectionFingerprint,
            string inventoryFingerprint,
            string[] scopeRoots,
            string[] scopeExclusions,
            string exclusionFingerprint,
            int categoryVersion,
            long modeRevision)
        {
            if (!ReferenceEquals(issuerToken, s_issuerToken))
                throw new InvalidOperationException(
                    "ApprovedPermanentPlan can only be issued by PermanentPolicy.Approve.");
            _issuerToken = issuerToken;
            _rule = new TrustedRule(rule);
            Template = template;
            _relativeSegments = CopyStrings(relativeSegments);
            TargetPath = targetPath;
            SelectionFingerprint = selectionFingerprint;
            InventoryFingerprint = inventoryFingerprint;
            _scopeRoots = CopyStrings(scopeRoots);
            _scopeExclusions = CopyStrings(scopeExclusions);
            ExclusionFingerprint = exclusionFingerprint;
            CategoryVersion = categoryVersion;
            ModeRevision = modeRevision;
        }

        internal static ApprovedPermanentPlan? Issue(
            object? issuanceToken,
            PermanentRule rule,
            string template,
            string[] relativeSegments,
            string targetPath,
            string selectionFingerprint,
            string inventoryFingerprint,
            string[] scopeRoots,
            string[] scopeExclusions,
            string exclusionFingerprint,
            int categoryVersion,
            long modeRevision)
        {
            if (!ReferenceEquals(issuanceToken, s_issuerToken)) return null;
            return new ApprovedPermanentPlan(
                issuanceToken, rule, template, relativeSegments, targetPath,
                selectionFingerprint, inventoryFingerprint, scopeRoots, scopeExclusions,
                exclusionFingerprint, categoryVersion, modeRevision);
        }

        public PermanentRule Rule => _rule.ToPublicRule();
        public string Template { get; }
        public ImmutableArray<string> RelativeSegments => ToImmutableArrayCopy(_relativeSegments);
        public string TargetPath { get; }
        public string SelectionFingerprint { get; }
        public string InventoryFingerprint { get; }
        public ImmutableArray<string> ScopeRoots => ToImmutableArrayCopy(_scopeRoots);
        public ImmutableArray<string> ScopeExclusions => ToImmutableArrayCopy(_scopeExclusions);
        public string ExclusionFingerprint { get; }
        public int CategoryVersion { get; }
        public long ModeRevision { get; }

        public bool TryConsume(
            long currentModeRevision,
            PathScope? currentScope,
            int currentCategoryVersion,
            EdgeIdleState currentEdgeIdleState,
            string? currentSelectionFingerprint,
            string? currentExclusionFingerprint,
            string? currentInventoryFingerprint)
        {
            if (Interlocked.CompareExchange(ref _consumed, 1, 0) != 0) return false;
            try
            {
                if (!ReferenceEquals(_issuerToken, s_issuerToken)) return false;
                if (currentScope is null) return false;
                if (currentModeRevision != ModeRevision) return false;
                if (currentCategoryVersion != CategoryVersion) return false;
                if (string.IsNullOrEmpty(currentSelectionFingerprint) ||
                    !string.Equals(currentSelectionFingerprint, SelectionFingerprint, StringComparison.Ordinal))
                    return false;
                if (string.IsNullOrEmpty(currentExclusionFingerprint) ||
                    !string.Equals(currentExclusionFingerprint, ExclusionFingerprint, StringComparison.Ordinal))
                    return false;
                if (string.IsNullOrEmpty(currentInventoryFingerprint) ||
                    !string.Equals(currentInventoryFingerprint, InventoryFingerprint, StringComparison.Ordinal))
                    return false;

                var currentRoots = SnapshotPaths(currentScope.Roots);
                if (currentRoots.Length == 0) return false;
                if (!PathSetsMatch(_scopeRoots, currentRoots)) return false;
                var currentExclusions = SnapshotPaths(currentScope.Excluded);
                var recomputedExclusionFingerprint = ComputeExclusionFingerprint(currentExclusions);
                if (!string.Equals(recomputedExclusionFingerprint, ExclusionFingerprint, StringComparison.Ordinal))
                    return false;

                if (!RulesById.TryGetValue((_rule.Source, _rule.Id), out var compiledRule)) return false;
                if (!RulesEquivalent(_rule, compiledRule)) return false;
                if (!TemplateValidForRule(compiledRule, Template, _relativeSegments)) return false;
                if (!TryNormalizeTargetPath(Template, _relativeSegments, out var currentTargetPath)) return false;
                if (!string.Equals(currentTargetPath, TargetPath, StringComparison.OrdinalIgnoreCase)) return false;
                // Only the compiled "edge" rule requires Idle at approval and consumption.
                // Edge state never blocks other applications or developer caches.
                if (compiledRule.RequiresEdgeIdle && currentEdgeIdleState != EdgeIdleState.Idle) return false;

                var snapshotScope = new PathScope(currentRoots, currentExclusions);
                return CanDeleteTarget(snapshotScope, currentTargetPath);
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }
    }

    private sealed class TrustedRule
    {
        private readonly string[] _templates;
        private readonly string[] _excludedTemplates;

        public PermanentSource Source { get; }
        public string Id { get; }
        public PermanentSection Section { get; }
        public string RawMode { get; }
        public bool RequiresEdgeIdle { get; }
        public bool SkipHardLinks { get; }

        public TrustedRule(PermanentRule rule)
            : this(rule.Source, rule.Id, rule.Section, rule.RawMode,
                CopyImmutableStrings(rule.Templates), CopyImmutableStrings(rule.ExcludedTemplates),
                rule.RequiresEdgeIdle, rule.SkipHardLinks)
        {
        }

        public TrustedRule(
            PermanentSource source, string id, PermanentSection section, string rawMode,
            string[] templates, string[] excludedTemplates, bool requiresEdgeIdle, bool skipHardLinks)
        {
            Source = source;
            Id = id;
            Section = section;
            RawMode = rawMode;
            RequiresEdgeIdle = requiresEdgeIdle;
            SkipHardLinks = skipHardLinks;
            _templates = CopyStrings(templates);
            _excludedTemplates = CopyStrings(excludedTemplates);
        }

        public IReadOnlyList<string> Templates => _templates;
        public IReadOnlyList<string> ExcludedTemplates => _excludedTemplates;

        public bool HasTemplate(string template) => Array.IndexOf(_templates, template) >= 0;
        public bool HasExcludedTemplate(string template) => Array.IndexOf(_excludedTemplates, template) >= 0;

        public PermanentRule ToPublicRule() => new(
            Source, Id, Section, RawMode,
            ToImmutableArrayCopy(_templates), ToImmutableArrayCopy(_excludedTemplates),
            RequiresEdgeIdle, SkipHardLinks);
    }

    private static readonly TrustedRule[] TrustedCacheRules = BuildTrustedCacheRules();
    private static readonly TrustedRule[] TrustedDevRules = BuildTrustedDevRules();

    public static ImmutableArray<PermanentRule> CacheRules => ToPublicRules(TrustedCacheRules);
    public static ImmutableArray<PermanentRule> DevRules => ToPublicRules(TrustedDevRules);

    private static readonly Dictionary<(PermanentSource, string), TrustedRule> RulesById = BuildRuleIndex();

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

    public static bool IsCacheRule(string? key) =>
        !string.IsNullOrEmpty(key) && RulesById.ContainsKey((PermanentSource.CacheCatalog, key));

    public static bool IsDevRule(string? id) =>
        !string.IsNullOrEmpty(id) && RulesById.ContainsKey((PermanentSource.DevCatalog, id));

    public static bool RuleRequiresEdgeIdle(PermanentSource source, string? id) =>
        !string.IsNullOrEmpty(id) && RulesById.TryGetValue((source, id), out var rule) && rule.RequiresEdgeIdle;

    /// <summary>
    /// Builds a candidate for a concrete local target only when its path matches
    /// one of the locked templates (or explicit exclusions) of the compiled rule.
    /// Returned candidates still have to pass Evaluate/Approve; unknown ids and
    /// unmatched paths fail closed.
    /// </summary>
    public static bool TryCreateCandidate(
        PermanentSource source, string? id, string? rawTag, string? rawMode, PermanentSection section,
        string? concretePath, out PermanentCandidate candidate)
    {
        candidate = null!;
        if (string.IsNullOrEmpty(id) || concretePath is null) return false;
        if (!RulesById.TryGetValue((source, id), out var rule)) return false;
        var normalized = PathScope.Normalize(concretePath);
        if (normalized is null) return false;
        foreach (var template in rule.Templates.Concat(rule.ExcludedTemplates))
        {
            if (!TryMatchLockedTemplate(template, normalized, out var segments)) continue;
            candidate = new PermanentCandidate(
                source, id, section, rawTag ?? "", rawMode ?? "", template, segments);
            return true;
        }
        return false;
    }

    private static bool TryMatchLockedTemplate(string template, string normalizedPath, out string[] segments)
    {
        segments = [];
        if (string.IsNullOrWhiteSpace(template)) return false;
        if (!TryParseTemplate(template, out var templateSegments)) return false;
        var parts = template.Split('\\');
        var envName = parts[0][1..^1];
        var envValue = Environment.GetEnvironmentVariable(envName);
        if (string.IsNullOrWhiteSpace(envValue) || envValue.Contains('%')) return false;
        var root = PathScope.Normalize(envValue);
        if (root is null || !PathScope.IsWithin(normalizedPath, root)) return false;
        if (normalizedPath.Equals(root, StringComparison.OrdinalIgnoreCase)) return false;
        var relative = normalizedPath[root.Length..].TrimStart('\\');
        if (relative.Length == 0) return false;
        var concreteSegments = relative.Split('\\');
        if (concreteSegments.Length != templateSegments.Length) return false;
        for (int i = 0; i < concreteSegments.Length; i++)
        {
            if (!SegmentMatches(templateSegments[i], concreteSegments[i])) return false;
        }
        segments = concreteSegments;
        return true;
    }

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

        var scopeRoots = SnapshotPaths(intent.Scope.Roots);
        if (scopeRoots.Length == 0)
            return Deny(PermanentDenyReason.EmptyScope, "scope has no root drives");
        var snapshotScope = new PathScope(scopeRoots, SnapshotPaths(intent.Scope.Excluded));
        var effectiveIntent = intent with { Scope = snapshotScope };
        var snapshotCandidate = SnapshotCandidate(candidate);

        var decision = snapshotCandidate.Source switch
        {
            PermanentSource.CacheCatalog => EvaluateCache(snapshotCandidate, effectiveIntent, catalogEntries ?? []),
            PermanentSource.DevCatalog => EvaluateDev(snapshotCandidate, effectiveIntent),
            _ => Deny(PermanentDenyReason.UnknownSource, $"unknown candidate source '{snapshotCandidate.Source}'"),
        };
        if (!decision.Allowed || decision.Rule is null) return decision;
        return ValidateTargetScope(snapshotCandidate, decision.Rule, snapshotScope);
    }

    /// Creates a single-use plan only when the candidate and intent pass the
    /// full permanent policy. expectedSelectionFingerprint must be captured by
    /// the caller before the user confirms permanent deletion and must match
    /// the selection fingerprint recomputed from the candidate at approval
    /// time. The inventory fingerprint must be captured before confirmation
    /// and is re-verified when the plan is consumed. The plan deep-copies the
    /// normalized scope into private immutable snapshots before it is issued.
    public static ApprovedPermanentPlan? Approve(
        PermanentCandidate candidate,
        PermanentIntent intent,
        string expectedSelectionFingerprint,
        string inventoryFingerprint)
    {
        if (candidate is null || intent is null) return null;
        if (string.IsNullOrWhiteSpace(expectedSelectionFingerprint) ||
            string.IsNullOrWhiteSpace(inventoryFingerprint)) return null;
        if (intent.Scope is null) return null;

        var snapshotCandidate = SnapshotCandidate(candidate);
        var confirmedSelectionFingerprint = ComputeSelectionFingerprint(snapshotCandidate);
        if (string.IsNullOrEmpty(confirmedSelectionFingerprint) ||
            !string.Equals(expectedSelectionFingerprint, confirmedSelectionFingerprint, StringComparison.Ordinal))
            return null;
        var scopeRoots = SnapshotPaths(intent.Scope.Roots);
        if (scopeRoots.Length == 0) return null;
        var scopeExclusions = SnapshotPaths(intent.Scope.Excluded);
        var snapshotScope = new PathScope(scopeRoots, scopeExclusions);
        var decision = Evaluate(snapshotCandidate, intent with { Scope = snapshotScope });
        if (!decision.Allowed || decision.Rule is null) return null;
        if (!RulesById.TryGetValue((decision.Rule.Source, decision.Rule.Id), out var compiledRule)) return null;
        if (!RulesEquivalent(decision.Rule, compiledRule)) return null;

        var template = snapshotCandidate.Template;
        var segments = SnapshotSegments(snapshotCandidate.RelativeSegments);
        if (!TemplateValidForRule(compiledRule, template, segments)) return null;
        if (!TryNormalizeTargetPath(template, segments, out var targetPath)) return null;
        if (!CanDeleteTarget(snapshotScope, targetPath)) return null;

        var selectionFingerprint = ComputeSelectionFingerprint(snapshotCandidate, targetPath);
        if (!string.Equals(confirmedSelectionFingerprint, selectionFingerprint, StringComparison.Ordinal))
            return null;

        return ApprovedPermanentPlan.Issue(
            PlanIssuanceToken,
            compiledRule.ToPublicRule(),
            template,
            segments,
            targetPath,
            selectionFingerprint,
            inventoryFingerprint,
            scopeRoots,
            scopeExclusions,
            ComputeExclusionFingerprint(scopeExclusions),
            intent.CategoryVersion,
            intent.ModeRevision);
    }

    public static string ComputeExclusionFingerprint(IEnumerable<string>? excluded)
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

    public static string ComputeSelectionFingerprint(PermanentCandidate candidate)
    {
        if (candidate is null) return "";
        var segments = candidate.RelativeSegments.IsDefault
            ? ImmutableArray<string>.Empty
            : candidate.RelativeSegments;
        var targetPath = TryNormalizeTargetPath(candidate.Template, segments, out var normalized)
            ? normalized
            : "";
        return ComputeSelectionFingerprint(candidate, targetPath);
    }

    private static string ComputeSelectionFingerprint(PermanentCandidate candidate, string targetPath)
    {
        var segments = candidate.RelativeSegments.IsDefault
            ? ImmutableArray<string>.Empty
            : candidate.RelativeSegments;
        var payload = new StringBuilder();
        payload.Append("source=").Append((int)candidate.Source).Append('\n');
        payload.Append("id=").Append(candidate.Id ?? "").Append('\n');
        payload.Append("section=").Append((int)candidate.Section).Append('\n');
        payload.Append("tag=").Append(candidate.RawTag ?? "").Append('\n');
        payload.Append("mode=").Append(candidate.RawMode ?? "").Append('\n');
        payload.Append("template=").Append(candidate.Template ?? "").Append('\n');
        payload.Append("segments=")
            .Append(string.Join("\\", segments.Select(segment => (segment ?? "").ToUpperInvariant())))
            .Append('\n');
        payload.Append("target=").Append((targetPath ?? "").ToUpperInvariant());
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload.ToString())));
    }

    public static IReadOnlyList<CatalogEntry> ParseCatalog(string json)
    {
        if (string.IsNullOrWhiteSpace(json)) return [];
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array) return [];
            var entries = new List<CatalogEntry>();
            foreach (var element in document.RootElement.EnumerateArray())
            {
                if (element.ValueKind != JsonValueKind.Object) return [];
                if (HasDuplicateProperties(element)) return [];
                var entry = element.Deserialize<CatalogEntry>();
                if (entry is null || !IsValidCatalogEntry(entry)) return [];
                entries.Add(entry);
            }
            return entries;
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool HasDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in element.EnumerateObject())
            {
                if (!names.Add(property.Name)) return true;
                if (HasDuplicateProperties(property.Value)) return true;
            }
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in element.EnumerateArray())
                if (HasDuplicateProperties(item)) return true;
        }
        return false;
    }

    private static bool IsValidCatalogEntry(CatalogEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.Key)) return false;
        if (string.IsNullOrWhiteSpace(entry.Tag)) return false;
        if (entry.Paths is null || entry.Paths.Count == 0) return false;
        return entry.Paths.All(path => !string.IsNullOrWhiteSpace(path));
    }

    private static PermanentDecision ValidateTargetScope(
        PermanentCandidate candidate, PermanentRule rule, PathScope scope)
    {
        if (!RulesById.TryGetValue((rule.Source, rule.Id), out var compiledRule) ||
            !RulesEquivalent(rule, compiledRule))
            return Deny(PermanentDenyReason.ForbiddenId,
                $"{rule.Id}: rule is not in the compiled permanent allowlist");
        if (scope.Roots.Count == 0)
            return Deny(PermanentDenyReason.EmptyScope, $"{rule.Id}: scope has no root drives");

        var segments = candidate.RelativeSegments.IsDefault
            ? ImmutableArray<string>.Empty
            : candidate.RelativeSegments;
        if (!TemplateValidForRule(compiledRule, candidate.Template, segments))
            return Deny(PermanentDenyReason.TemplateNotAllowed,
                $"{rule.Id}: candidate selection is not valid for the locked rule");
        if (!TryNormalizeTargetPath(candidate.Template, segments, out var targetPath))
            return Deny(PermanentDenyReason.InvalidTargetPath,
                $"{rule.Id}: target path for template '{candidate.Template}' cannot be normalized");
        if (!CanDeleteTarget(scope, targetPath))
        {
            if (scope.Excluded.Any(excluded =>
                    PathScope.IsWithin(targetPath, excluded) || PathScope.IsWithin(excluded, targetPath)))
                return Deny(PermanentDenyReason.ExcludedTarget,
                    $"{rule.Id}: target '{targetPath}' intersects an excluded path");
            return Deny(PermanentDenyReason.TargetOutOfScope,
                $"{rule.Id}: target '{targetPath}' is outside the active scope");
        }
        return PermanentDecision.Allow(compiledRule.ToPublicRule());
    }

    private static bool TemplateValidForRule(
        TrustedRule rule, string? template, IReadOnlyList<string> segments)
    {
        if (string.IsNullOrWhiteSpace(template)) return false;
        if (segments is null || segments.Count == 0) return false;
        if (rule.HasExcludedTemplate(template)) return false;
        if (!rule.HasTemplate(template)) return false;
        if (!TryParseTemplate(template, out var templateSegments)) return false;
        if (!ValidateRelativeSegments(segments, out _)) return false;
        if (!MatchesSegments(templateSegments, segments)) return false;
        foreach (var excluded in rule.ExcludedTemplates)
        {
            if (TryParseTemplate(excluded, out var excludedSegments) &&
                MatchesSegments(excludedSegments, segments))
                return false;
        }
        return true;
    }

    private static bool TryNormalizeTargetPath(
        string? template, IReadOnlyList<string> segments, out string targetPath)
    {
        targetPath = "";
        if (!TryParseTemplate(template ?? "", out var templateSegments)) return false;
        if (!ValidateRelativeSegments(segments, out _)) return false;
        if (!MatchesSegments(templateSegments, segments)) return false;

        var parts = template!.Split('\\');
        var expandedRoot = Environment.GetEnvironmentVariable(parts[0][1..^1]);
        if (string.IsNullOrWhiteSpace(expandedRoot) || expandedRoot.Contains('%')) return false;
        var root = PathScope.Normalize(expandedRoot);
        if (root is null) return false;

        try
        {
            var combined = root;
            foreach (var segment in segments) combined = Path.Combine(combined, segment);
            var normalized = PathScope.Normalize(combined);
            if (normalized is null) return false;
            targetPath = normalized;
            return true;
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    private static string[] SnapshotPaths(IEnumerable<string>? paths)
    {
        if (paths is null) return [];
        var snapshot = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var normalized = PathScope.Normalize(path);
            if (normalized is null || !seen.Add(normalized)) continue;
            snapshot.Add(normalized);
        }
        return [.. snapshot];
    }

    private static string[] SnapshotSegments(ImmutableArray<string> segments)
    {
        if (segments.IsDefaultOrEmpty) return [];
        var copy = new string[segments.Length];
        for (int i = 0; i < copy.Length; i++) copy[i] = segments[i];
        return copy;
    }

    private static PermanentCandidate SnapshotCandidate(PermanentCandidate candidate) => new(
        candidate.Source, candidate.Id, candidate.Section,
        candidate.RawTag, candidate.RawMode, candidate.Template,
        SnapshotSegments(candidate.RelativeSegments));

    private static bool PathSetsMatch(string[] bound, string[] current)
    {
        if (bound.Length == 0 || current.Length == 0) return false;
        if (bound.Length != current.Length) return false;
        var boundSet = new HashSet<string>(bound, StringComparer.OrdinalIgnoreCase);
        return current.All(boundSet.Contains);
    }

    private static bool RulesEquivalent(PermanentRule left, TrustedRule right) =>
        left.Source == right.Source
        && string.Equals(left.Id, right.Id, StringComparison.Ordinal)
        && left.Section == right.Section
        && string.Equals(left.RawMode, right.RawMode, StringComparison.Ordinal)
        && left.RequiresEdgeIdle == right.RequiresEdgeIdle
        && left.SkipHardLinks == right.SkipHardLinks
        && left.Templates.SequenceEqual(right.Templates, StringComparer.Ordinal)
        && left.ExcludedTemplates.SequenceEqual(right.ExcludedTemplates, StringComparer.Ordinal);

    private static bool RulesEquivalent(TrustedRule left, TrustedRule right) =>
        left.Source == right.Source
        && string.Equals(left.Id, right.Id, StringComparison.Ordinal)
        && left.Section == right.Section
        && string.Equals(left.RawMode, right.RawMode, StringComparison.Ordinal)
        && left.RequiresEdgeIdle == right.RequiresEdgeIdle
        && left.SkipHardLinks == right.SkipHardLinks
        && left.Templates.SequenceEqual(right.Templates, StringComparer.Ordinal)
        && left.ExcludedTemplates.SequenceEqual(right.ExcludedTemplates, StringComparer.Ordinal);

    private static bool CanDeleteTarget(PathScope? scope, string? targetPath)
    {
        if (scope is null || string.IsNullOrEmpty(targetPath)) return false;
        if (scope.Roots.Count == 0) return false;
        return scope.CanDelete(targetPath);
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
        foreach (var item in DevCatalogRules.TrustedGlobalCachesSnapshot())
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

    private static PermanentDecision EvaluateTemplateAndSegments(PermanentCandidate candidate, TrustedRule rule)
    {
        var template = candidate.Template;
        if (string.IsNullOrWhiteSpace(template))
            return Deny(PermanentDenyReason.InvalidTemplate, $"candidate template is empty for '{rule.Id}'");
        if (rule.HasExcludedTemplate(template))
            return Deny(PermanentDenyReason.ExcludedSubpath,
                $"{rule.Id}: template '{template}' is explicitly excluded from permanent deletion");
        if (!rule.HasTemplate(template))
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

        return PermanentDecision.Allow(rule.ToPublicRule());
    }

    private static bool ValidateRelativeSegments(IReadOnlyList<string>? segments, out string error)
    {
        error = "";
        if (segments is null || segments.Count == 0)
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

    private static bool MatchesSegments(string[] templateSegments, IReadOnlyList<string> concreteSegments)
    {
        if (templateSegments.Length != concreteSegments.Count) return false;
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

    private static bool TemplateSetMatches(IReadOnlyList<string> rawPaths, TrustedRule rule)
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

    private static ImmutableArray<PermanentRule> ToPublicRules(TrustedRule[] trustedRules)
    {
        var rules = new PermanentRule[trustedRules.Length];
        for (int i = 0; i < rules.Length; i++) rules[i] = trustedRules[i].ToPublicRule();
        return ImmutableCollectionsMarshal.AsImmutableArray(rules);
    }

    private static string[] CopyStrings(IEnumerable<string>? source) => source is null ? [] : [.. source];

    private static string[] CopyImmutableStrings(ImmutableArray<string> values)
    {
        if (values.IsDefaultOrEmpty) return [];
        var copy = new string[values.Length];
        for (int i = 0; i < copy.Length; i++) copy[i] = values[i];
        return copy;
    }

    private static ImmutableArray<string> ToImmutableArrayCopy(string[] source)
    {
        var copy = new string[source.Length];
        Array.Copy(source, copy, source.Length);
        return ImmutableCollectionsMarshal.AsImmutableArray(copy);
    }

    private static TrustedRule Cache(string id, params string[] templates) =>
        new(PermanentSource.CacheCatalog, id, PermanentSection.AppCaches, FolderMode,
            templates, [], false, false);

    private static TrustedRule ConditionalCache(
        string id, string[] templates, string[] excluded, bool requiresEdgeIdle = false) =>
        new(PermanentSource.CacheCatalog, id, PermanentSection.AppCaches, FolderMode,
            templates, excluded, requiresEdgeIdle, false);

    private static TrustedRule Dev(string id, string[] templates, string[] excluded) =>
        new(PermanentSource.DevCatalog, id, PermanentSection.DevGlobalCache, FolderMode,
            templates, excluded, false, true);

    private static TrustedRule[] BuildTrustedCacheRules() =>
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

    private static TrustedRule[] BuildTrustedDevRules() =>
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

    private static Dictionary<(PermanentSource, string), TrustedRule> BuildRuleIndex()
    {
        var index = new Dictionary<(PermanentSource, string), TrustedRule>();
        foreach (var rule in TrustedCacheRules.Concat(TrustedDevRules))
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
