using System.ComponentModel;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;
using PurgeWin.Models;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Controls;

public sealed partial class DriveScopeBar : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;
    private bool _syncing;
    private bool _selectionInProgress;
    private int _catalog = -1;

    public DriveScopeBar()
    {
        InitializeComponent();
        RefreshIcon.SizeChanged += (_, _) =>
            ElementCompositionPreview.GetElementVisual(RefreshIcon).CenterPoint = new(RefreshIcon.ActualSize / 2, 0);
        Loaded += (_, _) => { Store.PropertyChanged += OnStoreChanged; Loc.LanguageChanged += Sync; LiquidMotion.SettingsChanged += OnMotionSettingsChanged; Sync(); };
        Unloaded += (_, _) => { Store.PropertyChanged -= OnStoreChanged; Loc.LanguageChanged -= Sync; LiquidMotion.SettingsChanged -= OnMotionSettingsChanged; Spin(false); };
    }

    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PurgeStore.ScopeStatus) or nameof(PurgeStore.ScopeTitle)
            or nameof(PurgeStore.DriveCatalogVersion) or nameof(PurgeStore.IsCleaning)
            or nameof(PurgeStore.IsScanning) or nameof(PurgeStore.SelectedTab))
        {
            if (DispatcherQueue is { } q)
            {
                if (q.HasThreadAccess) Sync();
                else q.TryEnqueue(Sync);
            }
        }
    }

    private bool _spinning;
#if PURGE_UX_TEST
    internal bool TestSpinning => _spinning;
#endif

    private void OnMotionSettingsChanged() => DispatcherQueue.TryEnqueue(() => { if (IsLoaded) Sync(); });

    private void Spin(bool active)
    {
        if (active == _spinning) return;
        _spinning = active;
        var visual = ElementCompositionPreview.GetElementVisual(RefreshIcon);
        if (!active)
        {
            visual.StopAnimation("RotationAngleInDegrees");
            visual.RotationAngleInDegrees = 0;
            return;
        }

        var turn = visual.Compositor.CreateScalarKeyFrameAnimation();
        turn.Duration = TimeSpan.FromMilliseconds(750);
        turn.IterationBehavior = AnimationIterationBehavior.Forever;
        turn.InsertKeyFrame(0, 0);
        turn.InsertKeyFrame(1, 360, visual.Compositor.CreateLinearEasingFunction());
        visual.StartAnimation("RotationAngleInDegrees", turn);
    }

    private void Sync()
    {
        if (_selectionInProgress) return;
        _syncing = true;
        try
        {
            Visibility = Store.SelectedTab is AppTab.Overview or AppTab.About or AppTab.Settings ? Visibility.Collapsed : Visibility.Visible;
            if (_catalog != Store.DriveCatalogVersion)
            {
                var drives = Store.Drives.ToArray();
                if (PickerSourceChanged(drives)) DrivePicker.ItemsSource = drives;
                _catalog = Store.DriveCatalogVersion;
            }
            var source = DrivePicker.ItemsSource as IEnumerable<DriveVolumeItem> ?? Store.Drives;
            var selected = source.FirstOrDefault(d => string.Equals(d.Key, Store.Settings.SelectedDrive, StringComparison.OrdinalIgnoreCase));
            if (!ReferenceEquals(DrivePicker.SelectedItem, selected)) DrivePicker.SelectedItem = selected;
            DrivePicker.IsEnabled = !Store.IsCleaning;
            RefreshButton.IsEnabled = !Store.IsCleaning && !Store.IsScanning;
            ScopeLabel.Text = Loc.T("Afficher", "Show");
            ScopeStatus.Text = Store.ScopeStatus;
            StopButton.Content = Loc.T("Arrêter", "Stop");
            StopButton.Visibility = Store.IsScanning ? Visibility.Visible : Visibility.Collapsed;
            ScanRing.Visibility = Store.IsScanning ? Visibility.Visible : Visibility.Collapsed;
            ScanRing.IsActive = Store.IsScanning;
            Spin(IsLoaded && Visibility == Visibility.Visible && Store.IsScanning && LiquidMotion.Enabled);
            AutomationProperties.SetName(DrivePicker, Loc.T("Disque affiché dans toutes les analyses", "Drive shown in all scans"));
            AutomationProperties.SetName(RefreshButton, Loc.T("Actualiser les disques et analyser ce périmètre", "Refresh drives and scan this scope"));
            ToolTipService.SetToolTip(RefreshButton, Loc.T("Actualiser les disques et les résultats", "Refresh drives and results"));
        }
        finally { _syncing = false; }
    }

    private bool PickerSourceChanged(DriveVolumeItem[] drives)
    {
        if (DrivePicker.ItemsSource is not DriveVolumeItem[] current || current.Length != drives.Length) return true;
        for (int i = 0; i < current.Length; i++)
            if (!string.Equals(current[i].Key, drives[i].Key, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(current[i].PickerTitle, drives[i].PickerTitle, StringComparison.Ordinal))
                return true;
        return false;
    }

    private void OnDriveChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncing || DrivePicker.SelectedItem is not DriveVolumeItem drive) return;
        if (string.Equals(drive.Key, Store.Settings.SelectedDrive, StringComparison.OrdinalIgnoreCase)) return;
        _selectionInProgress = true;
        try { Store.SetDrive(drive.Key); }
        finally { _selectionInProgress = false; }
        DispatcherQueue.TryEnqueue(Sync);
    }
    private async void OnRefresh(object sender, RoutedEventArgs e) => await Store.RefreshCurrentScopeAsync();
    private void OnStop(object sender, RoutedEventArgs e) => Store.CancelScan();
}
