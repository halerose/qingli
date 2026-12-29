namespace PurgeWin.Services;

/// Snapshot storage for completed drive scopes. A scan in progress always
/// invalidates the previous snapshot for that scope instead of keeping it.
public sealed class ScopeSnapshotCache<T>
{
    private readonly Dictionary<string, T> _snapshots = new(StringComparer.OrdinalIgnoreCase);

    public bool TrySave(string key, T snapshot, bool scanning)
    {
        if (scanning)
        {
            _snapshots.Remove(key);
            return false;
        }
        _snapshots[key] = snapshot;
        return true;
    }

    public bool TryGet(string key, out T snapshot)
    {
        if (_snapshots.TryGetValue(key, out var found))
        {
            snapshot = found;
            return true;
        }
        snapshot = default!;
        return false;
    }

    public bool Remove(string key) => _snapshots.Remove(key);

    public bool Contains(string key) => _snapshots.ContainsKey(key);

    public void RemoveWhere(Func<T, bool> predicate)
    {
        List<string>? remove = null;
        foreach (var pair in _snapshots)
        {
            if (!predicate(pair.Value)) continue;
            remove ??= [];
            remove.Add(pair.Key);
        }
        if (remove is null) return;
        foreach (var key in remove) _snapshots.Remove(key);
    }

    public void ForEach(Action<T> action)
    {
        foreach (var snapshot in _snapshots.Values) action(snapshot);
    }

    public void Clear() => _snapshots.Clear();
}
