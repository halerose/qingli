using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Media;

namespace PurgeWin.Controls;

/// <summary>
/// Unified safety controller for every page ComboBox. It owns the
/// Loaded/Unloaded lifecycle of the DropDownClosed handler and the
/// IsDropDownOpen property-changed token, defers data/text/selection updates
/// while the dropdown is open, coalesces same-tick A -> B -> A selection changes
/// to the latest value, and invalidates queued dispatcher work after Unloaded.
/// </summary>
internal sealed class ComboBoxCoordinator
{
    private readonly ComboBox _combo;
    private readonly DependencyPropertyChangedCallback _dropDownOpenChanged;
    private long _dropDownOpenToken;
    private int _generation;
    private int _silenceDepth;
    private bool _attached;
    private bool _loaded;
    private bool _unloaded;
    private bool _selectionQueued;
    private bool _dispatchingSelection;
    private bool _applyingSelection;
    private bool _refreshPending;
    private Action? _deferredRefresh;

    internal ComboBoxCoordinator(ComboBox combo)
    {
        _combo = combo;
        _dropDownOpenChanged = OnDropDownOpenChanged;
        combo.Loaded += OnLoaded;
        combo.Unloaded += OnUnloaded;
        if (combo.IsLoaded)
        {
            _loaded = true;
            Attach();
        }
    }

    internal event Action? SelectionCommitted;

    internal void Refresh(Action apply, Action refreshAfterClose)
    {
        if (_combo.IsDropDownOpen || _applyingSelection || _selectionQueued || _dispatchingSelection || _unloaded)
        {
            _refreshPending = true;
            _deferredRefresh = refreshAfterClose;
            return;
        }
        _refreshPending = false;
        _deferredRefresh = null;
        Silently(apply);
    }

    internal void Silently(Action action)
    {
        _silenceDepth++;
        try { action(); }
        finally { _silenceDepth--; }
    }

    internal void Reselect()
    {
        int index = _combo.SelectedIndex;
        if (index < 0 || _combo.IsDropDownOpen) return;
        Silently(() =>
        {
            _combo.SelectedIndex = -1;
            _combo.SelectedIndex = index;
        });
    }

    internal void Collapse() => Collapse(_combo);

    internal static void Collapse(ComboBox combo)
    {
        if (combo.IsDropDownOpen) combo.IsDropDownOpen = false;
    }

    internal static void CollapseAll(DependencyObject root)
    {
        if (root is ComboBox combo)
        {
            Collapse(combo);
            return;
        }
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
            CollapseAll(VisualTreeHelper.GetChild(root, i));
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _unloaded = false;
        _generation++;
        _loaded = true;
        _selectionQueued = false;
        _dispatchingSelection = false;
        _applyingSelection = false;
        Attach();
        if (_refreshPending) DispatchDeferredRefresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _generation++;
        _loaded = false;
        _unloaded = true;
        Collapse();
        CloseTemplatePopup();
        Detach();
        _selectionQueued = false;
        _dispatchingSelection = false;
        _applyingSelection = false;
        _refreshPending = false;
        _deferredRefresh = null;
    }

    private void CloseTemplatePopup()
    {
        if (VisualTreeHelper.GetChildrenCount(_combo) == 0
            || VisualTreeHelper.GetChild(_combo, 0) is not FrameworkElement root
            || root.FindName("Popup") is not Popup { IsOpen: true } popup) return;
        popup.IsOpen = false;
    }

    private void Attach()
    {
        if (_attached) return;
        _attached = true;
        _combo.SelectionChanged += OnSelectionChanged;
        _combo.DropDownClosed += OnDropDownClosed;
        _dropDownOpenToken = _combo.RegisterPropertyChangedCallback(ComboBox.IsDropDownOpenProperty, _dropDownOpenChanged);
    }

    private void Detach()
    {
        if (!_attached) return;
        _attached = false;
        _combo.SelectionChanged -= OnSelectionChanged;
        _combo.DropDownClosed -= OnDropDownClosed;
        if (_dropDownOpenToken != 0)
        {
            long token = _dropDownOpenToken;
            _dropDownOpenToken = 0;
            try { _combo.UnregisterPropertyChangedCallback(ComboBox.IsDropDownOpenProperty, token); }
            catch { }
        }
    }

    private void OnDropDownOpenChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (_unloaded || sender is not ComboBox { IsDropDownOpen: false } combo) return;
        var queue = combo.DispatcherQueue;
        if (queue is null || !queue.TryEnqueue(() =>
        {
            if (_unloaded || IsTemplatePopupOpen()) return;
            OnDropDownClosed(sender, EventArgs.Empty);
        }))
        {
            if (!_unloaded && !IsTemplatePopupOpen()) OnDropDownClosed(sender, EventArgs.Empty);
        }
    }

    private bool IsTemplatePopupOpen()
    {
        if (VisualTreeHelper.GetChildrenCount(_combo) == 0
            || VisualTreeHelper.GetChild(_combo, 0) is not FrameworkElement root
            || root.FindName("Popup") is not Popup popup) return false;
        return popup.IsOpen;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_unloaded || _silenceDepth > 0 || _dispatchingSelection || _selectionQueued) return;
        _selectionQueued = true;
        int generation = _generation;
        if (!Enqueue(generation, () => FlushSelection(generation)))
        {
            _selectionQueued = false;
            FlushSelection(generation);
        }
    }

    private void FlushSelection(int generation)
    {
        if (!IsCurrent(generation)) return;
        _selectionQueued = false;
        if (_silenceDepth > 0 || _dispatchingSelection || _unloaded) return;
        _dispatchingSelection = true;
        _applyingSelection = true;
        try
        {
            Collapse();
            SelectionCommitted?.Invoke();
        }
        finally
        {
            _applyingSelection = false;
            _dispatchingSelection = false;
        }
        if (IsCurrent(generation)) DispatchDeferredRefresh();
    }

    private void OnDropDownClosed(object? sender, object e)
    {
        if (_unloaded) return;
        if (_selectionQueued || _applyingSelection || _dispatchingSelection) return;
        if (_refreshPending && !_combo.IsDropDownOpen) DispatchDeferredRefresh();
    }

    private void DispatchDeferredRefresh()
    {
        if (_unloaded || !_refreshPending || _combo.IsDropDownOpen || _selectionQueued
            || _applyingSelection || _dispatchingSelection) return;
        var refresh = _deferredRefresh;
        _refreshPending = false;
        _deferredRefresh = null;
        if (refresh is null) return;
        int generation = _generation;
        if (!Enqueue(generation, () => Refresh(refresh, refresh)))
        {
            if (IsCurrent(generation)) Refresh(refresh, refresh);
        }
    }

    private bool IsCurrent(int generation) =>
        generation == _generation && _loaded && !_unloaded && _combo.IsLoaded;

    private bool Enqueue(int generation, Action action)
    {
        var queue = _combo.DispatcherQueue;
        return queue is not null && queue.TryEnqueue(() =>
        {
            if (!IsCurrent(generation)) return;
            action();
        });
    }
}
