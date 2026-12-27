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
        TxtUpdateHeader.Text = text.Title;
        bool showCheck = state.Stage == UpdateStage.Checking || !state.HasUpdate;
        bool showUpdateAction = state.HasUpdate && !state.IsBusy;
        UpdateActions.Visibility = showCheck || showUpdateAction ? Visibility.Visible : Visibility.Collapsed;
        BtnCheckUpdate.Content = state.Stage == UpdateStage.Checking
            ? Loc.T("Vérification…", "Checking…") : Loc.T("Vérifier les mises à jour", "Check for updates");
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
        TxtVersion.Text = Loc.Format($"Version {UpdateService.CurrentVersion} pour Windows", $"Version {UpdateService.CurrentVersion} for Windows");
        LinkReleases.Content = Loc.T("Ouvrir les versions GitHub", "Open GitHub Releases", "打开 GitHub 发行页");
        TxtTagline.Text = Loc.T("Libérez votre PC. En toute sécurité.", "Declutter your PC. Safely.");
        TxtCard1Title.Text = Loc.T(
            "Corbeille par défaut et mode sûr optionnel",
            "Recycle Bin by Default & Optional Safe Mode",
            "默认回收站与可选安全模式");
        TxtCard1Body.Text = Loc.T(
            "Par défaut, le mode prudent envoie les fichiers nettoyés dans la Corbeille de Windows afin que vous puissiez les restaurer. Le mode sûr, activable uniquement pour la session en cours, supprime définitivement les seuls caches sûrs de la liste blanche après une confirmation distincte, sans passer par la Corbeille. Vider la Corbeille pour libérer de l’espace reste une action séparée, limitée aux volumes du résultat affiché.",
            "By default, Careful mode moves cleaned files to the Windows Recycle Bin so you can restore them. Safe mode, enabled only for the current session, permanently deletes only allowlisted safe caches after a separate confirmation, bypassing the Recycle Bin. Emptying the Recycle Bin to free space stays a separate action limited to the volumes from the displayed result.",
            "默认的谨慎模式会将清理的文件移入 Windows 回收站，方便你尝试恢复。安全模式仅在本次会话中生效，只会在单独确认后永久删除白名单内的安全缓存，不进入回收站。清空回收站释放空间仍是独立操作，且仅限当前结果涉及的目标卷。");
        TxtCard2Title.Text = Loc.T("Liste autorisée stricte", "Strict Allowlist Policy");
        TxtCard2Body.Text = Loc.T(
            "Seuls les répertoires et caches répertoriés dans le catalogue sont éligibles au nettoyage sécurisé ; la suppression définitive exige en plus la liste blanche positive compilée, une confirmation explicite et une vérification de volume à chaud.",
            "Only folders and caches listed in the catalog are eligible for safe cleaning; permanent deletion additionally requires the compiled positive allowlist, explicit confirmation, and live scope checks.",
            "只有目录和缓存清单中列出的项目才可安全清理；永久删除还必须通过编译期正面白名单、用户明确确认和实时范围校验。");
        TxtCard3Title.Text = Loc.T("Multi-disques & confidentialité", "Multiple drives & privacy");
        TxtCard3Body.Text = Loc.T(
            "L'analyse de vos disques reste locale. Aucune télémétrie n'est envoyée.",
            "Disk analysis stays local. No telemetry is sent.", "磁盘扫描在本地进行，应用不会发送遥测数据。");
        RefreshUpdate();
    }
}
