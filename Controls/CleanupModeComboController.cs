using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Controls;

/// Shared behaviour for the compact delete-mode ComboBox on the five cleanup subpages.
internal sealed class CleanupModeComboController
{
    private readonly ComboBox _combo;
    private readonly ComboBoxItem _recycleItem;
    private readonly ComboBoxItem _permanentItem;
    private readonly ComboBoxCoordinator _coordinator;
    private bool _loaded;

    internal CleanupModeComboController(ComboBox combo, ComboBoxItem recycleItem, ComboBoxItem permanentItem)
    {
        _combo = combo;
        _recycleItem = recycleItem;
        _permanentItem = permanentItem;
        _coordinator = new ComboBoxCoordinator(combo);
        _coordinator.SelectionCommitted += OnSelectionCommitted;
        combo.Loaded += OnLoaded;
        combo.Unloaded += OnUnloaded;
        ApplyState();
    }

    private PurgeStore Store => PurgeStore.Shared;

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loaded = true;
        var store = Store;
        store.PropertyChanged -= OnStoreChanged;
        store.PropertyChanged += OnStoreChanged;
        Loc.LanguageChanged -= RefreshState;
        Loc.LanguageChanged += RefreshState;
        ThemeBrushes.ThemeChanged -= RefreshState;
        ThemeBrushes.ThemeChanged += RefreshState;
        RefreshState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        _loaded = false;
        var store = Store;
        store.PropertyChanged -= OnStoreChanged;
        Loc.LanguageChanged -= RefreshState;
        ThemeBrushes.ThemeChanged -= RefreshState;
    }

    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PurgeStore.Mode) or nameof(PurgeStore.ModeRevision)
            or nameof(PurgeStore.CanSwitchMode))
            RefreshState();
    }

    private void RefreshState()
    {
        if (_combo.DispatcherQueue is { } queue && !queue.HasThreadAccess)
        {
            queue.TryEnqueue(RefreshState);
            return;
        }
        if (!_loaded) return;
        _coordinator.Refresh(ApplyState, RefreshState);
    }

    private void ApplyState()
    {
        var store = Store;
        bool textChanged = ComboBoxText.Set(_recycleItem, CleanupModeText.ComboOption(CleanupMode.Careful));
        textChanged |= ComboBoxText.Set(_permanentItem, CleanupModeText.ComboOption(CleanupMode.Safe));
        if (textChanged && _combo.SelectedIndex >= 0) _coordinator.Reselect();
        int index = store.Mode == CleanupMode.Safe ? 1 : 0;
        if (_combo.SelectedIndex != index) _combo.SelectedIndex = index;
        _combo.IsEnabled = store.CanSwitchMode;
        string description = CleanupModeText.Description(store.Mode);
        AutomationProperties.SetName(_combo, CleanupModeText.SwitchAutomationName());
        AutomationProperties.SetHelpText(_combo, description);
        ToolTipService.SetToolTip(_combo, description);
        ApplyModeHighlight(store.Mode == CleanupMode.Safe);
    }

    private void ApplyModeHighlight(bool permanent)
    {
        if (ThemeBrushes.IsHighContrast)
        {
            _combo.ClearValue(Control.ForegroundProperty);
            _combo.ClearValue(Control.BorderBrushProperty);
            return;
        }
        if (permanent)
        {
            var amber = ThemeBrushes.Get(_combo, "StatusCheckText");
            _combo.Foreground = amber;
            _combo.BorderBrush = amber;
        }
        else
        {
            _combo.ClearValue(Control.ForegroundProperty);
            _combo.ClearValue(Control.BorderBrushProperty);
        }
    }

    private void OnSelectionCommitted()
    {
        var store = Store;
        if (store.Mode == CleanupMode.Safe && _combo.SelectedIndex == 1) return;
        if (store.Mode == CleanupMode.Careful && _combo.SelectedIndex != 1) return;
        var target = _combo.SelectedIndex == 1 ? CleanupMode.Safe : CleanupMode.Careful;
        if (!store.TrySwitchMode(target)) RefreshState();
    }
}
