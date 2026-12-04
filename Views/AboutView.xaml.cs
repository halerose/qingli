using System.ComponentModel;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Services;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
        LinkReleases.NavigateUri = new Uri(UpdateRelease.ReleasesPage);
#if PURGE_UPDATE_PREVIEW
        BtnGitHubAccess.Visibility = Visibility.Collapsed;
#endif
        Loaded += (_, _) =>
        {
            Loc.LanguageChanged += SyncTexts;
            UpdateService.Shared.StateChanged += OnUpdateChanged;
            PurgeStore.Shared.PropertyChanged += OnStoreChanged;
            SyncTexts();
        };
        Unloaded += (_, _) =>
        {
            Loc.LanguageChanged -= SyncTexts;
            UpdateService.Shared.StateChanged -= OnUpdateChanged;
            PurgeStore.Shared.PropertyChanged -= OnStoreChanged;
        };
    }

    private void OnUpdateChanged(UpdateState state) => DispatcherQueue.TryEnqueue(RefreshUpdate);
    private void OnStoreChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PurgeStore.IsCleaning)) RefreshUpdate();
    }

    private async void BtnCheckUpdate_Click(object sender, RoutedEventArgs e) => await UpdateService.Shared.CheckAsync();
    private async void BtnDownloadUpdate_Click(object sender, RoutedEventArgs e) => await UpdatePresentation.ActAsync();
    private void BtnCancelUpdate_Click(object sender, RoutedEventArgs e) => UpdateService.Shared.CancelDownload();

    private async void BtnGitHubAccess_Click(object sender, RoutedEventArgs e)
    {
        var hint = new TextBlock
        {
            TextWrapping = TextWrapping.Wrap,
            Text = Loc.T("Limitez le jeton à halerose/qingli avec l’autorisation Contents en lecture. Le gestionnaire d’identifiants Windows conserve le jeton.",
                "Limit the token to halerose/qingli with read-only Contents access. Windows Credential Manager stores the token.",
                "请将令牌限定为 halerose/qingli，并授予 Contents 只读权限。令牌将保存在 Windows 凭据管理器中。")
        };
        var link = new HyperlinkButton
        {
            Content = Loc.T("Créer un jeton sur GitHub", "Create a token on GitHub", "在 GitHub 创建令牌"),
            NavigateUri = new Uri(UpdateCredentials.CreateTokenPage)
        };
        var input = new PasswordBox
        {
            Header = Loc.T("Jeton d’accès GitHub", "GitHub access token", "GitHub 访问令牌"),
            PasswordRevealMode = PasswordRevealMode.Hidden
        };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        AutomationProperties.SetLiveSetting(error, AutomationLiveSetting.Polite);
        var content = new StackPanel { Spacing = 8, Children = { hint, link, input, error } };
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            Title = BtnGitHubAccess.Content,
            Content = content,
            PrimaryButtonText = Loc.T("Enregistrer", "Save", "保存"),
            SecondaryButtonText = Loc.T("Supprimer le jeton", "Remove token", "移除令牌"),
            CloseButtonText = Loc.T("Annuler", "Cancel"),
            DefaultButton = ContentDialogButton.Close
        };
        void ShowError(string message)
        {
            error.Text = message;
            error.Visibility = Visibility.Visible;
            FrameworkElementAutomationPeer.CreatePeerForElement(error)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }

        bool saving = false;
        dialog.Closing += (_, args) => args.Cancel = saving;
        dialog.PrimaryButtonClick += async (_, args) =>
        {
            var token = input.Password.Trim();
            if (token.Length is 0 or > UpdateCredentials.MaxTokenLength
                || !token.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-'))
            {
                args.Cancel = true;
                ShowError(Loc.T("Saisissez un jeton GitHub valide.", "Enter a valid GitHub token.", "请输入有效的 GitHub 令牌。"));
                return;
            }

            var deferral = args.GetDeferral();
            saving = true;
            dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = input.IsEnabled = false;
            error.Visibility = Visibility.Collapsed;
            try { await UpdateService.SaveTokenAsync(token); }
            catch (Exception ex)
            {
                args.Cancel = true;
                ShowError(UpdatePresentation.ErrorText((ex as UpdateException)?.Error));
            }
            finally
            {
                saving = false;
                dialog.IsPrimaryButtonEnabled = dialog.IsSecondaryButtonEnabled = input.IsEnabled = true;
                deferral.Complete();
            }
        };
        dialog.SecondaryButtonClick += (_, args) =>
        {
            try { UpdateService.Credentials.Remove(); }
            catch (UpdateException ex)
            {
                args.Cancel = true;
                ShowError(UpdatePresentation.ErrorText(ex.Error));
            }
        };
        var result = await dialog.ShowAsync();
        input.Password = "";
        if (result is ContentDialogResult.Primary or ContentDialogResult.Secondary)
            await UpdateService.Shared.CheckAsync(credentialsChanged: true);
    }

    private void RefreshUpdate()
    {
        var state = UpdateService.Shared.State;
        var text = UpdatePresentation.From(state);
        TxtUpdateStatus.Text = text.Detail;
        TxtUpdateHeader.Text = text.Title;
        IconUpdateStatus.Glyph = text.Glyph;
        BadgeUpdateState.Visibility = state.HasUpdate ? Visibility.Visible : Visibility.Collapsed;
        TxtBadgeUpdateState.Text = state.Stage == UpdateStage.Ready ? Loc.T("Prêt", "Ready") : Loc.T("Nouveau", "New");
        BtnCheckUpdate.Content = state.Stage == UpdateStage.Checking
            ? Loc.T("Vérification…", "Checking…") : Loc.T("Vérifier les mises à jour", "Check for updates");
        BtnCheckUpdate.IsBusy = state.Stage == UpdateStage.Checking;
        BtnCheckUpdate.IsEnabled = !state.IsBusy;
        BtnGitHubAccess.IsEnabled = !state.IsBusy;
        BtnCheckUpdate.Visibility = state.Stage is UpdateStage.Ready or UpdateStage.Installing
            ? Visibility.Collapsed : Visibility.Visible;
        BtnDownloadUpdate.Visibility = state.HasUpdate ? Visibility.Visible : Visibility.Collapsed;
        BtnDownloadUpdate.Content = text.Action;
        BtnDownloadUpdate.IsEnabled = UpdatePresentation.CanAct(state);
        BtnDownloadUpdate.IsBusy = state.IsBusy;
        BtnCancelUpdate.Visibility = state.Stage == UpdateStage.Downloading ? Visibility.Visible : Visibility.Collapsed;
        BtnCancelUpdate.Content = Loc.T("Annuler", "Cancel");
        AboutDownloadProgress.Visibility = state.Stage is UpdateStage.Downloading or UpdateStage.Verifying
            ? Visibility.Visible : Visibility.Collapsed;
        AboutDownloadProgress.IsIndeterminate = state.Stage == UpdateStage.Verifying;
        AboutDownloadProgress.Value = state.Percent;
        AutomationProperties.SetName(AboutDownloadProgress, Loc.T("Progression du téléchargement", "Download progress"));
    }

    private void SyncTexts()
    {
        TxtVersion.Text = Loc.Format($"Version {UpdateService.CurrentVersion} pour Windows", $"Version {UpdateService.CurrentVersion} for Windows");
        BtnGitHubAccess.Content = Loc.T("Accès à GitHub", "GitHub access", "GitHub 访问");
        LinkReleases.Content = Loc.T("Ouvrir les versions GitHub", "Open GitHub Releases", "打开 GitHub 发行页");
        TxtTagline.Text = Loc.T("Libérez votre PC. En toute sécurité.", "Declutter your PC. Safely.");
        TxtCard1Title.Text = Loc.T("Corbeille par défaut", "Recycle Bin by Default");
        TxtCard1Body.Text = Loc.T(
            "Les fichiers nettoyés sont envoyés dans la Corbeille de Windows pour vous permettre de les restaurer.",
            "Cleaned files are moved to the Windows Recycle Bin so you can restore them.");
        TxtCard2Title.Text = Loc.T("Liste autorisée stricte", "Strict Allowlist Policy");
        TxtCard2Body.Text = Loc.T(
            "Seuls les répertoires et caches répertoriés dans le catalogue sont éligibles au nettoyage sécurisé.",
            "Only folders and caches listed in the catalog are eligible for safe cleaning.");
        TxtCard3Title.Text = Loc.T("Multi-disques & confidentialité", "Multiple drives & privacy");
        TxtCard3Body.Text = Loc.T(
            "L'analyse de vos disques reste locale. Aucune télémétrie n'est envoyée.",
            "Disk analysis stays local. No telemetry is sent.", "磁盘扫描在本地进行，应用不会发送遥测数据。");
        RefreshUpdate();
    }
}
