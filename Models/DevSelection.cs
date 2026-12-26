using System.ComponentModel;

namespace PurgeWin.Models;

public static class DevTabSelection
{
    public static bool? SelectAllState(IEnumerable<(bool CanSelect, bool IsSelected)> visible)
    {
        var selectable = 0;
        var selected = 0;
        foreach (var (canSelect, isSelected) in visible)
        {
            if (!canSelect) continue;
            selectable++;
            if (isSelected) selected++;
        }
        return selectable == 0 || selected == 0 ? false : selected == selectable ? true : null;
    }

    public static bool ShouldSelect(bool canSelect, bool selectAll) => canSelect && selectAll;
}

public interface IDevSelectableItem : INotifyPropertyChanged
{
    bool CanSelect { get; }
    bool IsSelected { get; set; }
}

public sealed class DevSelectionController
{
    private readonly Dictionary<IDevSelectableItem, PropertyChangedEventHandler> _handlers =
        new(ReferenceEqualityComparer.Instance);
    private readonly Action _notify;
    private bool _suppressDevSelectionNotify;

    public DevSelectionController(Action notify) => _notify = notify;

    public int AttachedCount => _handlers.Count;

    public bool IsSuppressed => _suppressDevSelectionNotify;

    public void Attach(IDevSelectableItem item)
    {
        if (_handlers.ContainsKey(item)) return;
        PropertyChangedEventHandler handler = (_, e) =>
        {
            if (e.PropertyName == nameof(IDevSelectableItem.IsSelected) && !_suppressDevSelectionNotify)
                _notify();
        };
        _handlers.Add(item, handler);
        item.PropertyChanged += handler;
    }

    public void Detach(IDevSelectableItem item)
    {
        if (_handlers.Remove(item, out var handler))
            item.PropertyChanged -= handler;
    }

    public void Synchronize(IEnumerable<IDevSelectableItem> items)
    {
        var snapshot = items.ToArray();
        var keep = new HashSet<IDevSelectableItem>(snapshot, ReferenceEqualityComparer.Instance);
        foreach (var item in _handlers.Keys.Where(item => !keep.Contains(item)).ToArray())
            Detach(item);
        foreach (var item in snapshot)
            Attach(item);
    }

    public void Clear()
    {
        foreach (var item in _handlers.Keys.ToArray())
            Detach(item);
    }

    public void SelectAll(IEnumerable<IDevSelectableItem> items, bool select)
    {
        try
        {
            _suppressDevSelectionNotify = true;
            foreach (var item in items)
                item.IsSelected = DevTabSelection.ShouldSelect(item.CanSelect, select);
        }
        finally
        {
            _suppressDevSelectionNotify = false;
        }
        _notify();
    }
}
