namespace PurgeWin.Services;

public enum CleanCategory { AppCaches, DevTools, LargeFiles, OneDrive, Uninstaller, Optimization, EverythingElse, DevGlobalCaches, DevDeep }

public enum CleanAvailability { None, ViewOnly, Cleanable }

public readonly record struct ScanVersionStamp(string ScopeKey, CleanCategory Category, long Version, string VolumeKey = "");

public readonly record struct ScanVersionEntry(string VolumeKey, CleanCategory Category, long Version);

public sealed class ScanVersionVector : IEquatable<ScanVersionVector>
{
    public static ScanVersionVector Empty { get; } = new([], [], [], complete: true);

    public ScanVersionVector(
        IEnumerable<ScanVersionEntry> entries,
        IEnumerable<string> volumeKeys,
        IEnumerable<CleanCategory> categories,
        bool complete)
    {
        Entries = entries.ToArray();
        VolumeKeys = volumeKeys.ToArray();
        Categories = categories.ToArray();
        Complete = complete;
    }

    public IReadOnlyList<ScanVersionEntry> Entries { get; }
    public IReadOnlyList<string> VolumeKeys { get; }
    public IReadOnlyList<CleanCategory> Categories { get; }
    public bool Complete { get; }

    public bool SameAs(ScanVersionVector? other)
    {
        if (other is null || Complete != other.Complete || Entries.Count != other.Entries.Count
            || VolumeKeys.Count != other.VolumeKeys.Count || Categories.Count != other.Categories.Count) return false;
        for (int i = 0; i < VolumeKeys.Count; i++)
            if (!string.Equals(VolumeKeys[i], other.VolumeKeys[i], StringComparison.OrdinalIgnoreCase)) return false;
        for (int i = 0; i < Categories.Count; i++)
            if (Categories[i] != other.Categories[i]) return false;
        for (int i = 0; i < Entries.Count; i++)
        {
            var left = Entries[i];
            var right = other.Entries[i];
            if (left.Category != right.Category || left.Version != right.Version
                || !string.Equals(left.VolumeKey, right.VolumeKey, StringComparison.OrdinalIgnoreCase)) return false;
        }
        return true;
    }

    public bool Equals(ScanVersionVector? other) => SameAs(other);
    public override bool Equals(object? obj) => obj is ScanVersionVector other && SameAs(other);
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(Complete);
        foreach (var volume in VolumeKeys) hash.Add(StringComparer.OrdinalIgnoreCase.GetHashCode(volume));
        foreach (var category in Categories) hash.Add(category);
        foreach (var entry in Entries)
            hash.Add(HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(entry.VolumeKey), entry.Category, entry.Version));
        return hash.ToHashCode();
    }
}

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

    private sealed class SlotKeyComparer : IEqualityComparer<(string Scope, string Volume, CleanCategory Category)>
    {
        public static SlotKeyComparer Instance { get; } = new();
        public bool Equals((string Scope, string Volume, CleanCategory Category) x, (string Scope, string Volume, CleanCategory Category) y) =>
            x.Category == y.Category
            && string.Equals(x.Scope, y.Scope, StringComparison.OrdinalIgnoreCase)
            && string.Equals(x.Volume, y.Volume, StringComparison.OrdinalIgnoreCase);
        public int GetHashCode((string Scope, string Volume, CleanCategory Category) obj) =>
            HashCode.Combine(
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Scope),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Volume),
                obj.Category);
    }

    private readonly object _sync = new();
    private readonly Dictionary<(string Scope, string Volume, CleanCategory Category), Slot> _slots = new(SlotKeyComparer.Instance);
    private string _activeScope = "";
    private string[] _activeVolumes = [];
    private long _nextVersion;

    public string ActiveScope
    {
        get { lock (_sync) return _activeScope; }
    }

    public static string NormalizeScope(string? scopeKey) => (scopeKey ?? "").Trim();

    public static string NormalizeVolume(string? volumeKey) => (volumeKey ?? "").Trim();

    public void SetActiveScope(string? scopeKey)
    {
        lock (_sync)
        {
            _activeScope = NormalizeScope(scopeKey);
            _activeVolumes = _activeScope.Length == 0 ? [] : [_activeScope];
        }
    }

    public void SetActiveScope(string? scopeKey, IEnumerable<string>? volumeKeys)
    {
        lock (_sync)
        {
            _activeScope = NormalizeScope(scopeKey);
            var volumes = (volumeKeys ?? [])
                .Select(NormalizeVolume)
                .Where(volume => volume.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(volume => volume, StringComparer.OrdinalIgnoreCase)
                .ToArray();
            _activeVolumes = volumes.Length > 0 ? volumes : _activeScope.Length == 0 ? [] : [_activeScope];
        }
    }

    public IReadOnlyList<string> ActiveVolumes
    {
        get { lock (_sync) return _activeVolumes.ToArray(); }
    }

    public ScanVersionStamp BeginScan(string? scopeKey, CleanCategory category)
    {
        var scope = NormalizeScope(scopeKey);
        return BeginScan(scopeKey, scope, category);
    }

    public ScanVersionStamp BeginScan(string? scopeKey, string? volumeKey, CleanCategory category)
    {
        var scope = NormalizeScope(scopeKey);
        var volume = NormalizeVolume(volumeKey);
        lock (_sync)
        {
            var slot = GetSlot(new(scope, volume, category));
            slot.CurrentVersion = ++_nextVersion;
            slot.PublishedVersion = null;
            slot.Complete = false;
            slot.Cleanable = false;
            return new ScanVersionStamp(scope, category, slot.CurrentVersion, volume);
        }
    }

    public long CurrentVersion(CleanCategory category)
    {
        lock (_sync)
        {
            long version = 0;
            foreach (var volume in _activeVolumes)
                if (GetExistingSlot(_activeScope, volume, category) is { } slot && slot.CurrentVersion > version)
                    version = slot.CurrentVersion;
            return version;
        }
    }

    public bool TryGetCurrentStamp(CleanCategory category, out ScanVersionStamp stamp)
    {
        lock (_sync)
        {
            if (_activeVolumes.Length != 1)
            {
                stamp = default;
                return false;
            }
            return TryGetCurrentStampLocked(_activeScope, _activeVolumes[0], category, out stamp);
        }
    }

    public bool TryGetCurrentStamp(CleanCategory category, string? volumeKey, out ScanVersionStamp stamp)
    {
        lock (_sync)
        {
            return TryGetCurrentStampLocked(_activeScope, NormalizeVolume(volumeKey), category, out stamp);
        }
    }

    public bool TryGetCurrentStamp(string? scopeKey, CleanCategory category, string? volumeKey, out ScanVersionStamp stamp)
    {
        lock (_sync)
        {
            return TryGetCurrentStampLocked(NormalizeScope(scopeKey), NormalizeVolume(volumeKey), category, out stamp);
        }
    }

    private bool TryGetCurrentStampLocked(string scope, string volume, CleanCategory category, out ScanVersionStamp stamp)
    {
        var slot = GetExistingSlot(scope, volume, category);
        if (slot is null || slot.CurrentVersion == 0)
        {
            stamp = default;
            return false;
        }
        stamp = new ScanVersionStamp(scope, category, slot.CurrentVersion, volume);
        return true;
    }

    public bool IsCurrent(ScanVersionStamp stamp)
    {
        lock (_sync) return IsCurrentLocked(stamp);
    }

    private bool IsCurrentLocked(ScanVersionStamp stamp)
    {
        var scope = NormalizeScope(stamp.ScopeKey);
        var volume = NormalizeVolume(stamp.VolumeKey);
        if (volume.Length == 0) volume = scope;
        if (!string.Equals(scope, _activeScope, StringComparison.OrdinalIgnoreCase)) return false;
        if (!_activeVolumes.Contains(volume, StringComparer.OrdinalIgnoreCase)) return false;
        var slot = GetExistingSlot(scope, volume, stamp.Category);
        return slot is not null && slot.CurrentVersion == stamp.Version;
    }

    public bool TryPublish(ScanVersionStamp stamp, bool complete, bool cleanable)
    {
        lock (_sync)
        {
            if (!IsCurrentLocked(stamp)) return false;
            var volume = NormalizeVolume(stamp.VolumeKey);
            if (volume.Length == 0) volume = NormalizeScope(stamp.ScopeKey);
            var slot = GetExistingSlot(NormalizeScope(stamp.ScopeKey), volume, stamp.Category);
            if (slot is null) return false;
            slot.PublishedVersion = stamp.Version;
            slot.Complete = complete;
            slot.Cleanable = complete && cleanable;
            return true;
        }
    }

    public void ClearCurrent(CleanCategory category)
    {
        lock (_sync)
        {
            foreach (var volume in _activeVolumes)
            {
                if (GetExistingSlot(_activeScope, volume, category) is not { } slot) continue;
                slot.PublishedVersion = null;
                slot.Complete = false;
                slot.Cleanable = false;
            }
        }
    }

    public void ClearCurrent(CleanCategory category, string? volumeKey)
    {
        var volume = NormalizeVolume(volumeKey);
        lock (_sync)
        {
            if (GetExistingSlot(_activeScope, volume, category) is not { } slot) return;
            slot.PublishedVersion = null;
            slot.Complete = false;
            slot.Cleanable = false;
        }
    }

    public CleanCategoryState Get(CleanCategory category)
    {
        lock (_sync)
        {
            if (category == CleanCategory.DevTools) return GetDevToolsAggregateLocked();
            return BuildStateLocked(_activeScope, _activeVolumes, category);
        }
    }

    public CleanCategoryState Get(CleanCategory category, string? volumeKey)
    {
        var volume = NormalizeVolume(volumeKey);
        lock (_sync)
        {
            if (category == CleanCategory.DevTools)
            {
                var global = GetVolumeStateLocked(_activeScope, volume, CleanCategory.DevGlobalCaches);
                var deep = GetVolumeStateLocked(_activeScope, volume, CleanCategory.DevDeep);
                var availability = CleanAvailability.None;
                if (global.CanView && deep.CanView)
                    availability = global.CanAutoClean && deep.CanAutoClean ? CleanAvailability.Cleanable : CleanAvailability.ViewOnly;
                return new CleanCategoryState(_activeScope, CleanCategory.DevTools,
                    Math.Max(global.ScanVersion, deep.ScanVersion), availability);
            }
            return GetVolumeStateLocked(_activeScope, volume, category);
        }
    }

    private CleanCategoryState GetVolumeStateLocked(string scope, string volume, CleanCategory category)
    {
        var slot = GetExistingSlot(scope, volume, category);
        var availability = CleanAvailability.None;
        if (slot is not null && slot.PublishedVersion == slot.CurrentVersion && slot.Complete)
            availability = slot.Cleanable ? CleanAvailability.Cleanable : CleanAvailability.ViewOnly;
        return new CleanCategoryState(scope, category, slot?.CurrentVersion ?? 0, availability);
    }

    private CleanCategoryState BuildStateLocked(string scope, string[] volumes, CleanCategory category)
    {
        long version = 0;
        if (volumes.Length == 0) return new CleanCategoryState(scope, category, 0, CleanAvailability.None);
        bool allComplete = true;
        bool allCleanable = true;
        foreach (var volume in volumes)
        {
            var slot = GetExistingSlot(scope, volume, category);
            if (slot is null || slot.PublishedVersion != slot.CurrentVersion || !slot.Complete)
            {
                allComplete = false;
                if (slot is not null && slot.CurrentVersion > version) version = slot.CurrentVersion;
                continue;
            }
            if (slot.CurrentVersion > version) version = slot.CurrentVersion;
            if (!slot.Cleanable) allCleanable = false;
        }
        var availability = allComplete
            ? (allCleanable ? CleanAvailability.Cleanable : CleanAvailability.ViewOnly)
            : CleanAvailability.None;
        return new CleanCategoryState(scope, category, version, availability);
    }

    private CleanCategoryState GetDevToolsAggregateLocked()
    {
        long version = 0;
        var availability = CleanAvailability.None;
        if (_activeVolumes.Length > 0)
        {
            bool allViewable = true;
            bool allCleanable = true;
            foreach (var volume in _activeVolumes)
            {
                var global = GetVolumeStateLocked(_activeScope, volume, CleanCategory.DevGlobalCaches);
                var deep = GetVolumeStateLocked(_activeScope, volume, CleanCategory.DevDeep);
                version = Math.Max(version, Math.Max(global.ScanVersion, deep.ScanVersion));
                if (!global.CanView || !deep.CanView)
                {
                    allViewable = false;
                    allCleanable = false;
                    continue;
                }
                if (!global.CanAutoClean || !deep.CanAutoClean) allCleanable = false;
            }
            if (allViewable)
                availability = allCleanable ? CleanAvailability.Cleanable : CleanAvailability.ViewOnly;
        }
        return new CleanCategoryState(_activeScope, CleanCategory.DevTools, version, availability);
    }

    public bool TryGetCompletedVector(
        string? scopeKey, IEnumerable<string>? volumeKeys, IEnumerable<CleanCategory>? categories, out ScanVersionVector vector)
    {
        var scope = NormalizeScope(scopeKey);
        var volumes = (volumeKeys ?? [])
            .Select(NormalizeVolume)
            .Where(volume => volume.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(volume => volume, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var categoryList = (categories ?? [])
            .Distinct()
            .OrderBy(category => (int)category)
            .ToArray();
        lock (_sync)
        {
            bool complete = string.Equals(scope, _activeScope, StringComparison.OrdinalIgnoreCase);
            var entries = new List<ScanVersionEntry>(volumes.Length * categoryList.Length);
            foreach (var volume in volumes)
            {
                foreach (var category in categoryList)
                {
                    var slot = GetExistingSlot(scope, volume, category);
                    long version = slot?.CurrentVersion ?? 0;
                    bool published = slot is not null && slot.CurrentVersion > 0
                        && slot.PublishedVersion == slot.CurrentVersion && slot.Complete;
                    if (!published) complete = false;
                    entries.Add(new ScanVersionEntry(volume, category, version));
                }
            }
            vector = new ScanVersionVector(entries, volumes, categoryList, complete);
            if (!complete) return false;
            return true;
        }
    }

    public ScanVersionVector CaptureCompletedVector(
        string? scopeKey, IEnumerable<string>? volumeKeys, IEnumerable<CleanCategory>? categories)
    {
        TryGetCompletedVector(scopeKey, volumeKeys, categories, out var vector);
        return vector;
    }

    public CleanHomeState BuildHomeState(long scopeRevision)
    {
        lock (_sync)
        {
            var categories = new Dictionary<CleanCategory, CleanCategoryState>();
            foreach (var category in Enum.GetValues<CleanCategory>())
                categories[category] = category == CleanCategory.DevTools
                    ? GetDevToolsAggregateLocked()
                    : BuildStateLocked(_activeScope, _activeVolumes, category);
            return new CleanHomeState(_activeScope, scopeRevision, categories);
        }
    }

    public void InvalidateScope(string? scopeKey)
    {
        var scope = NormalizeScope(scopeKey);
        lock (_sync)
        {
            foreach (var key in _slots.Keys.Where(key =>
                         string.Equals(key.Scope, scope, StringComparison.OrdinalIgnoreCase)
                         || string.Equals(key.Volume, scope, StringComparison.OrdinalIgnoreCase)).ToArray())
                _slots.Remove(key);
        }
    }

    public int InvalidateVolumes(IEnumerable<string>? volumeKeys, IEnumerable<CleanCategory>? categories = null)
    {
        var volumes = (volumeKeys ?? [])
            .Select(NormalizeVolume)
            .Where(volume => volume.Length > 0)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (volumes.Count == 0) return 0;
        HashSet<CleanCategory>? categoryFilter = categories?.ToHashSet();
        lock (_sync)
        {
            var removed = 0;
            foreach (var key in _slots.Keys.Where(key =>
                         volumes.Contains(key.Volume)
                         && (categoryFilter is null || categoryFilter.Contains(key.Category))).ToArray())
            {
                _slots.Remove(key);
                removed++;
            }
            return removed;
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _slots.Clear();
            _activeScope = "";
            _activeVolumes = [];
        }
    }

    private Slot GetSlot((string Scope, string Volume, CleanCategory Category) key)
    {
        if (!_slots.TryGetValue(key, out var slot))
        {
            slot = new Slot();
            _slots[key] = slot;
        }
        return slot;
    }

    private Slot? GetExistingSlot(string scope, string volume, CleanCategory category) =>
        _slots.TryGetValue((scope, volume, category), out var slot) ? slot : null;
}
