using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.Controls;

public sealed partial class UpdateDownloadStatus : UserControl
{
    public UpdateDownloadStatus() => InitializeComponent();

    internal void Update(UpdateState state)
    {
        Visibility = state.Stage is UpdateStage.Downloading or UpdateStage.Verifying
            ? Visibility.Visible : Visibility.Collapsed;
        CancelDownload.Visibility = state.Stage == UpdateStage.Downloading
            ? Visibility.Visible : Visibility.Collapsed;
        CancelDownload.Content = Loc.T("Annuler le téléchargement", "Cancel download", "取消下载");
        DownloadProgress.Value = state.Percent;
        AutomationProperties.SetName(DownloadProgress, Loc.T("Progression du téléchargement", "Download progress"));
    }

    private void OnCancelDownload(object sender, RoutedEventArgs e) => UpdateService.Shared.CancelDownload();
}
