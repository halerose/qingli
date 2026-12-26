using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using PurgeWin.Services;
using PurgeWin.Utilities;
using Windows.UI.ViewManagement;

namespace PurgeWin.Controls;

public sealed partial class CleanProgressFlyout : UserControl
{
    private readonly DispatcherTimer _refreshTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private readonly Storyboard _hintFade = new();
    private readonly Storyboard _entrance = new();
    private readonly UISettings _motionSettings = new();
    private CleanProgress? _progress;
    private CleanProgressSnapshot? _lastCleanSnapshot;
    private string? _lastCleanLanguage;
#if PURGE_UX_TEST
    private bool? _motionOverride;
    internal bool? MotionOverride { get => _motionOverride; set { _motionOverride = value; UpdateEmptyIndicator(); } }
    private bool AnimationsEnabled => _motionOverride ?? _motionSettings.AnimationsEnabled;
#else
    private bool AnimationsEnabled => _motionSettings.AnimationsEnabled;
#endif

    public CleanProgressFlyout()
    {
        InitializeComponent();
        AddAnimation(_hintFade, ProgressHint, "Opacity", 0.55, 1, 150);
        AddAnimation(_entrance, ProgressCard, "Opacity", 0.25, 1, 220);
        AddAnimation(_entrance, EntranceOffset, "Y", 18, 0, 220, new CubicEase { EasingMode = EasingMode.EaseOut });
        _refreshTimer.Tick += (_, _) => RefreshProgress();
        Loaded += (_, _) =>
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) _motionSettings.AnimationsEnabledChanged += OnAnimationsEnabledChanged;
            UpdateVisibility();
        };
        Unloaded += (_, _) =>
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041)) _motionSettings.AnimationsEnabledChanged -= OnAnimationsEnabledChanged;
            StopAnimations();
        };
    }

    internal void SetProgress(CleanProgress? progress)
    {
        if (ReferenceEquals(_progress, progress)) return;
        if (_progress is not null) _progress.PhaseChanged -= OnPhaseChanged;
        _progress = progress;
        if (_progress is not null) _progress.PhaseChanged += OnPhaseChanged;
        // Waiting for apps can hand off to cleaning on this same dispatcher turn.
        if (progress is not null || !DispatcherQueue.TryEnqueue(UpdateVisibility))
            UpdateVisibility();
    }

    private void UpdateVisibility()
    {
        if (_progress is null)
        {
            StopAnimations();
            _lastCleanSnapshot = null;
            ProgressHint.Text = "";
            Visibility = Visibility.Collapsed;
            ProgressBar.IsIndeterminate = false;
            EmptySpinner.IsActive = false;
            EmptyIndicator.Visibility = Visibility.Collapsed;
            return;
        }

        bool appearing = Visibility == Visibility.Collapsed;
        Visibility = Visibility.Visible;
        RefreshProgress(animateHint: !appearing);
        UpdateEmptyIndicator();
        if (!IsLoaded) return;
        if (appearing && AnimationsEnabled) _entrance.Begin();
        _refreshTimer.Start();
    }

    private void StopAnimations()
    {
        _refreshTimer.Stop();
        _hintFade.Stop();
        _entrance.Stop();
        EmptySpinner.IsActive = false;
    }

    private void OnPhaseChanged()
    {
        if (DispatcherQueue.HasThreadAccess) RefreshProgress();
        else DispatcherQueue.TryEnqueue(RefreshProgress);
    }

    private void OnAnimationsEnabledChanged(UISettings sender, object args) => DispatcherQueue.TryEnqueue(() =>
    {
        if (!AnimationsEnabled) { _hintFade.Stop(); _entrance.Stop(); }
        UpdateEmptyIndicator();
    });

    private void UpdateEmptyIndicator()
    {
        bool emptying = _progress?.Snapshot.Stage == CleanStage.EmptyingBin;
        EmptyIndicator.Visibility = emptying ? Visibility.Visible : Visibility.Collapsed;
        EmptySpinner.IsActive = emptying && AnimationsEnabled && IsLoaded;
        EmptySpinner.Visibility = EmptySpinner.IsActive ? Visibility.Visible : Visibility.Collapsed;
        ProgressBar.Visibility = emptying ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void RefreshProgress() => RefreshProgress(animateHint: true);

    private void RefreshProgress(bool animateHint)
    {
        if (_progress?.Snapshot is not { } state) return;
        UpdateEmptyIndicator();
        if (_lastCleanSnapshot == state && _lastCleanLanguage == Loc.CurrentLanguage) return;
        _lastCleanSnapshot = state;
        _lastCleanLanguage = Loc.CurrentLanguage;

        bool counted = state.Total > 0 && state.Stage is not (CleanStage.Preparing or CleanStage.CheckingTemporary
            or CleanStage.WaitingForApps or CleanStage.EmptyingBin or CleanStage.Refreshing);
        ProgressBar.IsIndeterminate = !counted;
        ProgressCount.Visibility = counted ? Visibility.Visible : Visibility.Collapsed;
        if (counted)
        {
            ProgressBar.Maximum = state.Total;
            ProgressBar.Value = state.Processed;
            long percent = 100L * state.Processed / state.Total;
            ProgressCount.Text = Loc.Format($"{state.Processed}/{state.Total} traités ({percent} %)",
                $"{state.Processed}/{state.Total} processed ({percent}%)");
        }
        AutomationProperties.SetName(ProgressBar, Loc.T("Progression du nettoyage", "Cleaning progress", "清理进度"));

        string title = state.Title;
        string hint = state.Stage switch
        {
            CleanStage.CheckingTemporary => Loc.T("Vérification des fichiers temporaires…", "Checking temporary files…", "正在检查临时文件…"),
            CleanStage.Measuring => Loc.Format($"Calcul de la taille de {title}", $"Measuring {title}"),
            CleanStage.Recycling => Loc.Format($"Envoi à la Corbeille : {title}", $"Moving to Recycle Bin: {title}"),
            CleanStage.Deleting => Loc.T($"Suppression définitive : {title}", $"Permanently deleting: {title}", $"正在永久删除：{title}"),
            CleanStage.Cleaning when state.Total == 0 => Loc.T("Aucune cible à traiter", "No targets to process", "没有需要处理的目标"),
            CleanStage.Cleaning => Loc.Format($"Nettoyage de {title}", $"Cleaning {title}"),
            CleanStage.WaitingForApps => Loc.T("Attente de la fermeture des applications", "Waiting for apps to close", "正在等待应用关闭"),
            CleanStage.EmptyingBin => Loc.T("Vidage de la Corbeille", "Emptying Recycle Bin", "正在清空回收站"),
            CleanStage.Refreshing when state.BinResult == BinEmptyResult.Emptied => Loc.T("Corbeille vidée · Actualisation des résultats", "Recycle Bin emptied · Refreshing results", "回收站已清空 · 正在刷新结果"),
            CleanStage.Refreshing when state.BinResult == BinEmptyResult.Incomplete => Loc.T("Corbeille non entièrement vidée · Actualisation des résultats", "Recycle Bin not fully emptied · Refreshing results", "回收站未能完全清空 · 正在刷新结果"),
            CleanStage.Refreshing => Loc.T("Actualisation des résultats", "Refreshing results", "正在刷新结果"),
            _ => Loc.T("Inventaire des cibles à nettoyer", "Inventorying cleanup targets", "正在盘点清理目标")
        };
        if (ProgressHint.Text == hint) return;
        ProgressHint.Text = hint;
        _hintFade.Stop();
        if (animateHint && AnimationsEnabled) _hintFade.Begin();
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            FrameworkElementAutomationPeer.CreatePeerForElement(ProgressHint)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static void AddAnimation(Storyboard storyboard, DependencyObject target, string property,
        double from, double to, int milliseconds, EasingFunctionBase? ease = null)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, Duration = TimeSpan.FromMilliseconds(milliseconds), EasingFunction = ease,
            FillBehavior = FillBehavior.Stop, EnableDependentAnimation = true
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        storyboard.Children.Add(animation);
    }
}
