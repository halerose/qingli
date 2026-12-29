using System.Collections.Specialized;
using System.ComponentModel;
using PurgeWin.Services;

namespace PurgeWin.Views;

/// Invalidates a confirmation as soon as its scope, mode, category version, collection, or selection changes.
internal sealed partial class ConfirmationGuard : IDisposable
{
    private readonly Func<ConfirmationSnapshot> _current;
    private readonly ConfirmationSnapshot _expected;
    private readonly Func<bool> _matches;
    private readonly List<INotifyCollectionChanged> _collections = [];
    private readonly List<INotifyPropertyChanged> _items = [];
    private readonly bool _trackCollectionChanges;
    private bool _changed;
    internal ConfirmationSnapshot Expected => _expected;

    internal ConfirmationGuard(Func<ConfirmationSnapshot> current, Func<bool> matches,
        bool trackCollectionChanges = true)
    {
        _current = current;
        _expected = current();
        _matches = matches;
        _trackCollectionChanges = trackCollectionChanges;
    }

    internal void Watch<T>(IEnumerable<T> items, bool selections) where T : INotifyPropertyChanged
    {
        if (items is INotifyCollectionChanged collection)
        {
            _collections.Add(collection);
            collection.CollectionChanged += CollectionChanged;
        }
        if (!selections) return;
        foreach (var item in items)
        {
            _items.Add(item);
            item.PropertyChanged += ItemChanged;
        }
    }

    private void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_trackCollectionChanges) _changed = true;
    }
    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "IsSelected") _changed = true;
    }
    internal bool IsValid()
    {
        var current = _current();
        return !_changed && _expected.Matches(current)
            && !current.Context.Token.IsCancellationRequested && _matches();
    }
    public void Dispose()
    {
        foreach (var collection in _collections) collection.CollectionChanged -= CollectionChanged;
        foreach (var item in _items) item.PropertyChanged -= ItemChanged;
    }
}
