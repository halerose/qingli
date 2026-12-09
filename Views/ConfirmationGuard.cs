using System.Collections.Specialized;
using System.ComponentModel;
using PurgeWin.ViewModels;
using PurgeWin.Services;

namespace PurgeWin.Views;

/// Invalidates a confirmation as soon as its scope, collection, or selection changes.
internal sealed class ConfirmationGuard : IDisposable
{
    private readonly PurgeStore _store;
    private readonly long _revision;
    private readonly ScanContext _context;
    private readonly Func<bool> _matches;
    private readonly List<INotifyCollectionChanged> _collections = [];
    private readonly List<INotifyPropertyChanged> _items = [];
    private bool _changed;

    internal ConfirmationGuard(PurgeStore store, Func<bool> matches)
    {
        _store = store;
        _revision = store.ScopeRevision;
        _context = store.CurrentScanContext;
        _matches = matches;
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

    private void CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => _changed = true;
    private void ItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "IsSelected") _changed = true;
    }
    internal bool IsValid() => !_changed && _store.ScopeRevision == _revision &&
        ReferenceEquals(_store.CurrentScanContext, _context) && !_context.Token.IsCancellationRequested && _matches();
    public void Dispose()
    {
        foreach (var collection in _collections) collection.CollectionChanged -= CollectionChanged;
        foreach (var item in _items) item.PropertyChanged -= ItemChanged;
    }
}
