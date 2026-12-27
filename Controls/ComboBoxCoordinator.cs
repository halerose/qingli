using Microsoft.UI.Xaml.Controls;

namespace PurgeWin.Controls;

internal sealed class ComboBoxCoordinator
{
    private readonly ComboBox _combo;
    private int _silenceDepth;
    private bool _selectionQueued;
    private bool _dispatchingSelection;
    private bool _applyingSelection;
    private bool _refreshPending;
    private Action? _deferredRefresh;

    internal ComboBoxCoordinator(ComboBox combo)
    {
        _combo = combo;
        combo.SelectionChanged += OnSelectionChanged;
        combo.DropDownClosed += OnDropDownClosed;
        combo.RegisterPropertyChangedCallback(ComboBox.IsDropDownOpenProperty, (sender, _) =>
        {
            if (sender is ComboBox { IsDropDownOpen: false }) OnDropDownClosed(sender, EventArgs.Empty);
        });
    }

    internal event Action? SelectionCommitted;

    internal void Refresh(Action apply, Action refreshAfterClose)
    {
        if (_combo.IsDropDownOpen || _applyingSelection || _selectionQueued || _dispatchingSelection)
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
        if (index < 0) return;
        Silently(() =>
        {
            _combo.SelectedIndex = -1;
            _combo.SelectedIndex = index;
        });
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_silenceDepth > 0 || _dispatchingSelection || _selectionQueued) return;
        _selectionQueued = true;
        if (!Enqueue(FlushSelection))
        {
            _selectionQueued = false;
            FlushSelection();
        }
    }

    private void FlushSelection()
    {
        _selectionQueued = false;
        if (_silenceDepth > 0 || _dispatchingSelection) return;
        _dispatchingSelection = true;
        _applyingSelection = true;
        try { SelectionCommitted?.Invoke(); }
        finally
        {
            _applyingSelection = false;
            _dispatchingSelection = false;
        }
        DispatchDeferredRefresh();
    }

    private void OnDropDownClosed(object? sender, object e)
    {
        if (_selectionQueued || _applyingSelection || _dispatchingSelection) return;
        if (_refreshPending && !_combo.IsDropDownOpen) DispatchDeferredRefresh();
    }

    private void DispatchDeferredRefresh()
    {
        if (!_refreshPending || _combo.IsDropDownOpen || _selectionQueued || _applyingSelection) return;
        var refresh = _deferredRefresh;
        _refreshPending = false;
        _deferredRefresh = null;
        if (refresh is null) return;
        if (!Enqueue(() => Refresh(refresh, refresh)))
            Refresh(refresh, refresh);
    }

    private bool Enqueue(Action action)
    {
        var queue = _combo.DispatcherQueue;
        return queue is not null && queue.TryEnqueue(() => action());
    }
}
