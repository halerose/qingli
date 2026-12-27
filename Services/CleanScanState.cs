namespace PurgeWin.Services;

public enum CleanCategory { AppCaches, DevTools, LargeFiles, OneDrive, Uninstaller, Optimization, EverythingElse, DevGlobalCaches, DevDeep }

public enum CleanAvailability { None, ViewOnly, Cleanable }

public readonly record struct ScanVersionStamp(string ScopeKey, CleanCategory Category, long Version);

public readonly record struct CleanCategoryState(
    string ScopeKey, CleanCategory Category, long ScanVersion, CleanAvailability Availability)
{
    public bool CanView => Availability is CleanAvailability.ViewOnly or CleanAvailability.Cleanable;
    public bool CanAutoClean => Availability == CleanAvailability.Cleanable;
}

public sealed class CleanHomeState
{
    private readonly IReadOnlyDictionary<CleanCategory, CleanCategoryState> _categories;

    public CleanHomeState(string scopeKey, long scopeRevision, IReadOnlyDictionary<CleanCategory, CleanCategoryState> categories)
    {
        ScopeKey = scopeKey;
        ScopeRevision = scopeRevision;
        _categories = categories;
    }

    public string ScopeKey { get; }
    public long ScopeRevision { get; }
    public IReadOnlyDictionary<CleanCategory, CleanCategoryState> Categories => _categories;
    public CleanCategoryState this[CleanCategory category] => _categories[category];
    public bool CanView(CleanCategory category) => _categories.TryGetValue(category, out var state) && state.CanView;
    public bool CanAutoClean(CleanCategory category) => _categories.TryGetValue(category, out var state) && state.CanAutoClean;
}

public sealed class CleanStateLedger
{
    private sealed class Slot
    {
        public long CurrentVersion;
        public long? PublishedVersion;
        public bool Complete;
        public bool Cleanable;
    }

    private sealed class ScopeCategoryComparer : IEqualityComparer<(string Scope, CleanCategory Category)>
    {
        public static ScopeCategoryComparer Instance { get; } = new();
        public bool Equals((string Scope, CleanCategory Category) x, (string Scope, CleanCategory Category) y) =>
            x.Category == y.Category && string.Equals(x.Scope, y.Scope, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Scope, CleanCategory Category) obj) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Scope), obj.Category);
    }

    private readonly Dictionary<(string Scope, CleanCategory Category), Slot> _slots = new(ScopeCategoryComparer.Instance);
    private string _activeScope = "";
    private long _nextVersion;

    public string ActiveScope => _activeScope;

    public static string NormalizeScope(string? scopeKey) => (scopeKey ?? "").Trim();

    public void SetActiveScope(string? scopeKey) => _activeScope = NormalizeScope(scopeKey);

    public ScanVersionStamp BeginScan(string? scopeKey, CleanCategory category)
    {
        var scope = NormalizeScope(scopeKey);
        var slot = GetSlot(scope, category);
        slot.CurrentVersion = ++_nextVersion;
        slot.PublishedVersion = null;
        slot.Complete = false;
        slot.Cleanable = false;
        return new ScanVersionStamp(scope, category, slot.CurrentVersion);
    }

    public long CurrentVersion(CleanCategory category) => GetExistingSlot(_activeScope, category)?.CurrentVersion ?? 0;

    public bool TryGetCurrentStamp(CleanCategory category, out ScanVersionStamp stamp)
    {
        var slot = GetExistingSlot(_activeScope, category);
        if (slot is null || slot.CurrentVersion == 0)
        {
            stamp = default;
            return false;
        }
        stamp = new ScanVersionStamp(_activeScope, category, slot.CurrentVersion);
        return true;
    }

    public bool IsCurrent(ScanVersionStamp stamp)
    {
        if (!string.Equals(stamp.ScopeKey, _activeScope, StringComparison.OrdinalIgnoreCase)) return false;
        var slot = GetExistingSlot(stamp.ScopeKey, stamp.Category);
        return slot is not null && slot.CurrentVersion == stamp.Version;
    }

    public bool TryPublish(ScanVersionStamp stamp, bool complete, bool cleanable)
    {
        if (!IsCurrent(stamp) || GetExistingSlot(stamp.ScopeKey, stamp.Category) is not { } slot) return false;
        slot.PublishedVersion = stamp.Version;
        slot.Complete = complete;
        slot.Cleanable = complete && cleanable;
        return true;
    }

    public void ClearCurrent(CleanCategory category)
    {
        if (GetExistingSlot(_activeScope, category) is not { } slot) return;
        slot.PublishedVersion = null;
        slot.Complete = false;
        slot.Cleanable = false;
    }

    public CleanCategoryState Get(CleanCategory category)
    {
        if (category == CleanCategory.DevTools) return GetDevToolsAggregate();
        var slot = GetExistingSlot(_activeScope, category);
        var availability = CleanAvailability.None;
        if (slot is not null && slot.PublishedVersion == slot.CurrentVersion && slot.Complete)
            availability = slot.Cleanable ? CleanAvailability.Cleanable : CleanAvailability.ViewOnly;
        return new CleanCategoryState(_activeScope, category, slot?.CurrentVersion ?? 0, availability);
    }

    private CleanCategoryState GetDevToolsAggregate()
    {
        var global = Get(CleanCategory.DevGlobalCaches);
        var deep = Get(CleanCategory.DevDeep);
        var availability = CleanAvailability.None;
        if (global.CanView && deep.CanView)
            availability = global.CanAutoClean && deep.CanAutoClean ? CleanAvailability.Cleanable : CleanAvailability.ViewOnly;
        return new CleanCategoryState(_activeScope, CleanCategory.DevTools,
            Math.Max(global.ScanVersion, deep.ScanVersion), availability);
    }

    public CleanHomeState BuildHomeState(long scopeRevision)
    {
        var categories = new Dictionary<CleanCategory, CleanCategoryState>();
        foreach (var category in Enum.GetValues<CleanCategory>())
            categories[category] = Get(category);
        return new CleanHomeState(_activeScope, scopeRevision, categories);
    }

    public void InvalidateScope(string? scopeKey)
    {
        var scope = NormalizeScope(scopeKey);
        foreach (var key in _slots.Keys.Where(key => string.Equals(key.Scope, scope, StringComparison.OrdinalIgnoreCase)).ToArray())
            _slots.Remove(key);
    }

    public void Reset()
    {
        _slots.Clear();
        _activeScope = "";
    }

    private Slot GetSlot(string scope, CleanCategory category)
    {
        var key = (scope, category);
        if (!_slots.TryGetValue(key, out var slot))
        {
            slot = new Slot();
            _slots[key] = slot;
        }
        return slot;
    }

    private Slot? GetExistingSlot(string scope, CleanCategory category) =>
        _slots.TryGetValue((scope, category), out var slot) ? slot : null;
}
