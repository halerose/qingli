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
    private int _catalog = -1;
    private string _appliedLanguage = "";
    private string[] _appliedTitles = [];
    private readonly ComboBoxCoordinator _driveCombo;
    private bool _inline;

    public bool Inline
    {
        get => _inline;
        set
        {
            _inline = value;
            DrivePicker.MinWidth = value ? 156 : 170;
            if (IsLoaded) Sync();
        }
    }

    public DriveScopeBar()
    {
        InitializeComponent();
        _driveCombo = new ComboBoxCoordinator(DrivePicker);
        _driveCombo.SelectionCommitted += OnDriveCommitted;
        RefreshIcon.SizeChanged += (_, _) =>
            ElementCompositionPreview.GetElementVisual(RefreshIcon).CenterPoint = new(RefreshIcon.ActualSize / 2, 0);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Store.PropertyChanged -= OnStoreChanged;
        Store.PropertyChanged += OnStoreChanged;
        Loc.LanguageChanged -= Sync;
        Loc.LanguageChanged += Sync;
        LiquidMotion.SettingsChanged -= OnMotionSettingsChanged;
        LiquidMotion.SettingsChanged += OnMotionSettingsChanged;
        Sync();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        Store.PropertyChanged -= OnStoreChanged;
        Loc.LanguageChanged -= Sync;
        LiquidMotion.SettingsChanged -= OnMotionSettingsChanged;
        Spin(false);
    }

    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PurgeStore.ScopeStatus) or nameof(PurgeStore.ScopeTitle)
            or nameof(PurgeStore.DriveCatalogVersion) or nameof(PurgeStore.IsCleaning)
            or nameof(PurgeStore.IsScanning) or nameof(PurgeStore.SelectedTab)
            or nameof(PurgeStore.ScanError) or nameof(PurgeStore.CachePhase) or nameof(PurgeStore.DevPhase)
            or nameof(PurgeStore.LargePhase) or nameof(PurgeStore.OneDrivePhase)
            or nameof(PurgeStore.UninstallPhase) or nameof(PurgeStore.EverythingElsePhase))
        {
            Sync();
        }
    }

    private bool _spinning;
#if PURGE_UX_TEST
    internal bool TestSpinning => _spinning;
#endif

    private void OnMotionSettingsChanged()
    {
        if (DispatcherQueue is not { } queue) return;
        queue.TryEnqueue(() =>
        {
            if (!IsLoaded) return;
            Sync();
        });
    }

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
        if (DispatcherQueue is not { } q) return;
        if (!q.HasThreadAccess)
        {
            q.TryEnqueue(Sync);
            return;
        }
        if (!IsLoaded) return;
        _driveCombo.Refresh(UpdateDrivePicker, Sync);
        bool visible = _inline || Store.SelectedTab == AppTab.DiskMap;
        if (!visible) _driveCombo.Collapse();
        Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        ScopeStatus.Text = Store.ScopeStatus;
        bool exceptional = !Store.HasActiveDrives || Store.IsCleaning || Store.IsScanning
            || !string.IsNullOrEmpty(Store.ScanError)
            || new[] { Store.CachePhase, Store.DevPhase, Store.LargePhase, Store.OneDrivePhase,
                Store.UninstallPhase, Store.EverythingElsePhase }.Contains(ScanPhase.Failed);
        ScopeStatus.Visibility = exceptional && !_inline ? Visibility.Visible : Visibility.Collapsed;
        StopButton.Content = Loc.T("Arrêter", "Stop");
        StopButton.Visibility = Store.IsScanning ? Visibility.Visible : Visibility.Collapsed;
        ScanRing.Visibility = Store.IsScanning ? Visibility.Visible : Visibility.Collapsed;
        ScanRing.IsActive = Store.IsScanning;
        ScopeTail.Visibility = ScopeStatus.Visibility == Visibility.Visible || ScanRing.Visibility == Visibility.Visible
            ? Visibility.Visible : Visibility.Collapsed;
        Spin(IsLoaded && Visibility == Visibility.Visible && Store.IsScanning && LiquidMotion.Enabled);
        string scopeTip = Store.ScopeStatus;
        ToolTipService.SetToolTip(DrivePicker, scopeTip);
        ToolTipService.SetToolTip(RefreshIcon, scopeTip);
        AutomationProperties.SetName(DrivePicker, Loc.T("Disque affiché dans toutes les analyses", "Drive shown in all scans"));
        AutomationProperties.SetHelpText(DrivePicker, scopeTip);
    }

    private void UpdateDrivePicker()
    {
        var drives = Store.Drives.ToArray();
        bool languageChanged = !string.Equals(_appliedLanguage, Loc.CurrentLanguage, StringComparison.Ordinal);
        bool sourceChanged = languageChanged || (_catalog != Store.DriveCatalogVersion && PickerSourceChanged(drives));
        if (sourceChanged)
        {
            if (languageChanged)
            {
                DrivePicker.ItemsSource = null;
                DrivePicker.ItemsSource = drives;
            }
            else
            {
                DrivePicker.ItemsSource = drives;
            }
            _appliedLanguage = Loc.CurrentLanguage;
            _appliedTitles = drives.Select(d => d.PickerTitle).ToArray();
        }
        _catalog = Store.DriveCatalogVersion;
        var source = DrivePicker.ItemsSource as IEnumerable<DriveVolumeItem> ?? drives;
        var selected = source.FirstOrDefault(d => string.Equals(d.Key, Store.Settings.SelectedDrive, StringComparison.OrdinalIgnoreCase));
        if (!ReferenceEquals(DrivePicker.SelectedItem, selected)) DrivePicker.SelectedItem = selected;
        DrivePicker.IsEnabled = !Store.IsCleaning;
    }

    private bool PickerSourceChanged(DriveVolumeItem[] drives)
    {
        if (DrivePicker.ItemsSource is not DriveVolumeItem[] current || current.Length != drives.Length
            || _appliedTitles.Length != drives.Length) return true;
        for (int i = 0; i < current.Length; i++)
            if (!string.Equals(current[i].Key, drives[i].Key, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(_appliedTitles[i], drives[i].PickerTitle, StringComparison.Ordinal))
                return true;
        return false;
    }

    private void OnDriveCommitted()
    {
        if (DrivePicker.SelectedItem is not DriveVolumeItem drive) return;
        if (string.Equals(drive.Key, Store.Settings.SelectedDrive, StringComparison.OrdinalIgnoreCase)) return;
        Store.SetDrive(drive.Key);
    }

    private void OnStop(object sender, RoutedEventArgs e) => Store.CancelScan();
}
