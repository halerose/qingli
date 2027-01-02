using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;
using Windows.UI.ViewManagement;

namespace PurgeWin.Views;

public sealed partial class AboutView : UserControl
{
    private readonly UISettings _motionSettings = new();
    private readonly Storyboard _checkResultTransition = new();
    private UpdateStage _lastUpdateStage;

    public AboutView()
    {
        InitializeComponent();
        LinkReleases.NavigateUri = new Uri(UpdateRelease.ReleasesPage);
        foreach (var target in new[] { TxtUpdateHeader, TxtUpdateStatus })
        {
            var fade = new DoubleAnimation
            {
                From = 0.65,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(160),
                FillBehavior = FillBehavior.Stop
            };
            Storyboard.SetTarget(fade, target);
            Storyboard.SetTargetProperty(fade, nameof(Opacity));
            _checkResultTransition.Children.Add(fade);
        }

        Loaded += (_, _) =>
        {
            _lastUpdateStage = UpdateService.Shared.State.Stage;
            Loc.LanguageChanged += SyncTexts;
            UpdateService.Shared.StateChanged += OnUpdateChanged;
            PurgeStore.Shared.PropertyChanged += OnStoreChanged;
            SyncTexts();
        };
        Unloaded += (_, _) =>
        {
            _checkResultTransition.Stop();
            Loc.LanguageChanged -= SyncTexts;
            UpdateService.Shared.StateChanged -= OnUpdateChanged;
            PurgeStore.Shared.PropertyChanged -= OnStoreChanged;
        };
    }

    private void OnUpdateChanged(UpdateState state) => DispatcherQueue.TryEnqueue(() =>
    {
        bool checkFinished = _lastUpdateStage == UpdateStage.Checking && state.Stage != UpdateStage.Checking;
        _lastUpdateStage = state.Stage;
        if (state.Stage == UpdateStage.Checking) _checkResultTransition.Stop();
        RefreshUpdate();
        if (checkFinished && IsLoaded && _motionSettings.AnimationsEnabled) _checkResultTransition.Begin();
    });

    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PurgeStore.IsCleaning)) RefreshUpdate();
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e) => await UpdateService.Shared.CheckAsync();
    private async void BtnDownloadUpdate_Click(object sender, RoutedEventArgs e) => await UpdatePresentation.ActAsync();

    private void RefreshUpdate()
    {
        var state = UpdateService.Shared.State;
        var text = UpdatePresentation.From(state);
        TxtUpdateStatus.Text = text.Detail;
        TxtUpdateStatus.Visibility = string.IsNullOrEmpty(text.Detail) ? Visibility.Collapsed : Visibility.Visible;
        TxtUpdateHeader.Text = text.Title;
        bool showCheck = state.Stage == UpdateStage.Checking || !state.HasUpdate;
        bool showUpdateAction = state.HasUpdate && !state.IsBusy;
        bool checkFailed = state.Stage == UpdateStage.CheckFailed;
        UpdateIcon.IsWarning = checkFailed;
        UpdateActions.Visibility = Visibility.Visible;
        BtnCheckUpdate.Content = state.Stage == UpdateStage.Checking
            ? Loc.T("Vérification…", "Checking…")
            : checkFailed
                ? Loc.T("Réessayer", "Retry", "重试")
                : Loc.T("Vérifier les mises à jour", "Check for updates");
        BtnCheckUpdate.IsBusy = state.Stage == UpdateStage.Checking;
        BtnCheckUpdate.IsEnabled = !state.IsBusy;
        BtnCheckUpdate.Visibility = showCheck ? Visibility.Visible : Visibility.Collapsed;
        BtnDownloadUpdate.Visibility = showUpdateAction ? Visibility.Visible : Visibility.Collapsed;
        BtnDownloadUpdate.Content = text.Action;
        AutomationProperties.SetName(BtnDownloadUpdate, text.Action);
        BtnDownloadUpdate.IsEnabled = UpdatePresentation.CanAct(state);
        AboutDownloadStatus.Update(state);
    }

    private void SyncTexts()
    {
        TxtAboutTitle.Text = Loc.T("À propos de Purge", "About Purge", "关于 Purge");
        TxtVersion.Text = Loc.Format($"Version {UpdateService.CurrentVersion} pour Windows", $"Version {UpdateService.CurrentVersion} for Windows");
        LinkReleases.Content = Loc.T("Ouvrir les versions GitHub", "Open GitHub Releases", "打开 GitHub 发行页");
        TxtCard1Title.Text = Loc.T("Suppression et récupération", "Deletion & Recovery", "删除与恢复");
        TxtBullet1Title.Text = Loc.T("Corbeille par défaut", "Recycle Bin by default", "默认移入回收站");
        TxtBullet1Body.Text = Loc.T(
            "Vous pouvez essayer de les restaurer depuis la Corbeille Windows.",
            "You can try to restore them from the Windows Recycle Bin.",
            "可在 Windows 回收站中尝试恢复。");
        TxtBullet2Title.Text = Loc.T("Suppression définitive sur demande", "Permanent deletion by choice", "永久删除条件");
        TxtBullet2Body.Text = Loc.T(
            "Seuls les caches de la liste de sécurité peuvent être supprimés définitivement, après vérification de la portée et confirmation explicite ; l'autorisation ne vaut que pour cette session.",
            "Only caches on the safety list can be permanently deleted; scope is re-checked and confirmed separately, and authorization applies to this session only.",
            "仅可永久删除安全清单内的缓存，核对范围并单独确认后，授权仅本次会话有效。");
        TxtBullet3Title.Text = Loc.T("Vider la Corbeille séparément", "Emptying the Recycle Bin is separate", "独立清空回收站");
        TxtBullet3Body.Text = Loc.T(
            "Vide uniquement la Corbeille des volumes concernés par ce résultat.",
            "Only empties the Recycle Bin on the target volumes of this result.",
            "仅清空本次结果涉及的目标卷上的回收站。");
        TxtCard3Title.Text = Loc.T("Multi-disques & confidentialité", "Multiple drives & privacy", "多磁盘扫描与隐私");
        TxtCard3Body.Text = Loc.T(
            "Analyse des disques locale, aucune télémétrie envoyée.",
            "Disk analysis stays local. No telemetry is sent.", "磁盘扫描在本地运行，不发送遥测数据。");
        RefreshUpdate();
    }
}
