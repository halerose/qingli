using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Models;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

/// Purge for Windows: Welcome -> First Scan -> Results with
/// SizeComparisonCatalog anchor and choice between Clean Safe Now or Review First.
public sealed partial class OnboardingOverlay : UserControl
{
    private PurgeStore Store => PurgeStore.Shared;

    public OnboardingOverlay()
    {
        InitializeComponent();
        Loc.LanguageChanged += () => SafeDispatch(SyncTexts);
        Store.PropertyChanged += (_, e) =>
        {
            if (Visibility == Visibility.Visible && e.PropertyName is nameof(PurgeStore.TotalReclaimableBytes)
                or nameof(PurgeStore.SafeBytes) or nameof(PurgeStore.SafeCount))
            {
                SafeDispatch(SyncResults);
            }
        };
        Loaded += (_, _) => SafeDispatch(SyncTexts);
    }

    private void SafeDispatch(Action action)
    {
        if (DispatcherQueue is { } q)
        {
            if (q.HasThreadAccess) action();
            else q.TryEnqueue(() => action());
        }
    }

    public void ShowWelcome()
    {
        StepWelcome.Visibility = Visibility.Visible;
        StepResults.Visibility = Visibility.Collapsed;
        Visibility = Visibility.Visible;
        SyncTexts();
    }

    private void SyncTexts()
    {
        TxtWelcomeTitle.Text = Loc.T("Bienvenue dans Purge", "Welcome to Purge");
        TxtWelcomeSub.Text = Loc.T(
            "Libérez de l'espace sur vos disques en toute sécurité.",
            "Declutter your drives safely and transparently.");
        TxtPillar1Title.Text = Loc.T("✓ Corbeille Windows par défaut", "✓ Recycle Bin by default");
        TxtPillar1Sub.Text = Loc.T(
            "Par défaut, « Corbeille » permet de tenter une restauration. « Définitif » vaut pour la session en cours et ne supprime que les caches sûrs de la liste blanche, après une confirmation distincte, sans passer par la Corbeille.",
            "By default, files move to the Recycle Bin, where you can try to restore them. Permanent applies to this session and permanently deletes only allowlisted safe caches after a separate confirmation.",
            "默认选择「回收站」，之后可尝试恢复。「永久删除」仅在本次会话生效，并在单独确认后删除白名单内的安全缓存。");
        TxtPillar2Title.Text = Loc.T("✓ Liste blanche vérifiée & Multi-disques", "✓ Strict Allowlist & Multi-Drive Scan");
        TxtPillar2Sub.Text = Loc.T(
            "Analyse vos disques (C:, D:, E:...) hors ligne sans toucher à vos mots de passe ou sessions. Seuls les caches de la liste blanche sont éligibles à la suppression définitive.",
            "Scans your drives (C:, D:, E:...) offline without touching your passwords or logins. Only allowlisted caches can be permanently deleted.",
            "离线扫描磁盘（C:、D:、E: 等），不会触碰密码或登录会话。仅白名单内的缓存才可永久删除。");
        BtnStartScan.Content = Loc.T("Voir les résultats de l'analyse →", "See Scan Results →");

        TxtResultsKicker.Text = Loc.T("ESPACE RÉCUPÉRABLE DÉTECTÉ", "RECLAIMABLE SPACE FOUND");
        BtnReviewFirst.Content = Loc.T("Tout examiner d'abord", "Review everything first");
        SyncResults();
    }

    private void SyncResults()
    {
        if (Visibility != Visibility.Visible) return;
        long total = Store.TotalReclaimableBytes;
        long safe = Store.SafeBytes;
        TxtResultsBytes.Text = ByteFormatter.Format(total > 0 ? total : safe);

        var cmp = SizeComparisonCatalog.Describe(total > 0 ? total : safe);
        if (cmp is { } c)
        {
            ComparisonChip.Visibility = Visibility.Visible;
            TxtComparison.Text = c.Label;
        }
        else
        {
            ComparisonChip.Visibility = Visibility.Collapsed;
        }

        TxtSafeLine.Text = Loc.Format(
            $"Nettoyage rapide estimé à {ByteFormatter.Format(safe)} ({Store.SafeCount} éléments)",
            $"Quick cleanup estimate of {ByteFormatter.Format(safe)} ({Store.SafeCount} items)");
        TxtReviewLine.Text = Loc.Format(
            $"Encore {ByteFormatter.Format(Math.Max(0, total - safe))} à examiner séparément.",
            $"Another {ByteFormatter.Format(Math.Max(0, total - safe))} to review separately.");

        BtnCleanSafeNow.Content = safe > 0
            ? Loc.Format($"Envoyer {ByteFormatter.Format(safe)} à la Corbeille", $"Move {ByteFormatter.Format(safe)} to Recycle Bin")
            : Loc.T("Continuer", "Continue");
    }

    private void OnStartScanClick(object sender, RoutedEventArgs e)
    {
        StepWelcome.Visibility = Visibility.Collapsed;
        StepResults.Visibility = Visibility.Visible;
        SyncResults();
    }

    private async void OnCleanSafeNowClick(object sender, RoutedEventArgs e)
    {
        CompleteOnboarding();
        if (Store.SafeBytes > 0)
            await Store.CleanSafeToRecycleBinAsync(CleanupOrigin.OnboardingQuickClean);
    }

    private void OnReviewFirstClick(object sender, RoutedEventArgs e)
    {
        CompleteOnboarding();
        Store.SelectedTab = AppTab.Overview;
    }

    private void CompleteOnboarding()
    {
        Store.Settings.HasCompletedOnboarding = true;
        Store.SaveSettings();
        Visibility = Visibility.Collapsed;
    }
}
