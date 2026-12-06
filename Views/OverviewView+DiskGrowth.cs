using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Services;
using PurgeWin.Utilities;

namespace PurgeWin.Views;

public sealed partial class OverviewView
{
    private enum GrowthNotice { None, Cancelled, Failed }

    private readonly DiskGrowth _diskGrowth = new(() => AppData.Folder);
    private CancellationTokenSource? _growthScan;
    private DiskGrowthResult? _growthResult;
    private GrowthNotice _growthNotice;
    private long _growthScopeRevision;
#if PURGE_UX_TEST
    internal Func<CancellationToken, Task<DiskGrowthResult>>? GrowthScanOverride { get; set; }
#endif

    private async void OnScanDiskGrowth(object sender, RoutedEventArgs e)
    {
        if (_growthScan is not null || Store.IsAllDrives || !Store.HasActiveDrives || Store.IsCleaning) return;
        var context = Store.CurrentScanContext;
        using var scan = new CancellationTokenSource();
        _growthScan = scan;
        _growthResult = null;
        _growthNotice = GrowthNotice.None;
        RefreshDiskGrowth();
        try
        {
#if PURGE_UX_TEST
            var result = GrowthScanOverride is { } testScan ? await testScan(scan.Token)
                : await _diskGrowth.ScanAsync(context.Key, context.Scope, scan.Token);
#else
            var result = await _diskGrowth.ScanAsync(context.Key, context.Scope, scan.Token);
#endif
            if (ReferenceEquals(context, Store.CurrentScanContext)) _growthResult = result;
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(context, Store.CurrentScanContext)) _growthNotice = GrowthNotice.Cancelled;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (ReferenceEquals(context, Store.CurrentScanContext)) _growthNotice = GrowthNotice.Failed;
        }
        finally
        {
            _growthScan = null;
            RefreshDiskGrowth();
        }
    }

    private void OnCancelDiskGrowth(object sender, RoutedEventArgs e)
    {
        _growthScan?.Cancel();
        RefreshDiskGrowth();
    }

    private void RefreshDiskGrowth()
    {
        if (DispatcherQueue is { } queue && !queue.HasThreadAccess) { queue.TryEnqueue(RefreshDiskGrowth); return; }
        if (_growthScopeRevision != Store.ScopeRevision)
        {
            _growthScopeRevision = Store.ScopeRevision;
            _growthScan?.Cancel();
            _growthResult = null;
            _growthNotice = GrowthNotice.None;
        }

        bool canSelect = !Store.IsAllDrives && Store.HasActiveDrives;
        bool scanning = _growthScan is not null;
        BtnDiskGrowth.IsEnabled = canSelect && !scanning && !Store.IsCleaning;
        BtnDiskGrowth.IsBusy = scanning;
        BtnCancelDiskGrowth.Visibility = scanning ? Visibility.Visible : Visibility.Collapsed;
        BtnCancelDiskGrowth.IsEnabled = _growthScan is { IsCancellationRequested: false };
        DiskGrowthTitle.Text = Loc.T("Croissance des dossiers", "Folder growth");
        BtnDiskGrowth.Content = Loc.T("Analyser les dossiers", "Scan folders");
        BtnCancelDiskGrowth.Content = Loc.T("Annuler", "Cancel");

        string status = DiskGrowthMessage();
        if (DiskGrowthStatusText.Text != status)
        {
            DiskGrowthStatusText.Text = status;
            FrameworkElementAutomationPeer.CreatePeerForElement(DiskGrowthStatusText)
                ?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        }
        DiskGrowthDetails.Visibility = canSelect ? Visibility.Visible : Visibility.Collapsed;
        DiskGrowthDetails.Text = Loc.T(
            "Purge additionne la taille des fichiers dans les dossiers à la racine. Chaque comparaison réussie devient la prochaine référence pour ce périmètre.",
            "Purge adds up file sizes in top-level folders. Each successful comparison becomes the next baseline for that scope.");

        DiskGrowthRows.Children.Clear();
        var result = _growthResult;
        DiskGrowthRows.Visibility = result is { Growth.Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (result is not null)
        {
            foreach (var item in result.Growth)
            {
                var path = Path.Combine(Store.Settings.SelectedDrive, item.Name);
                var row = new Grid { ColumnSpacing = 12 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var folder = new TextBlock { Text = path, TextTrimming = TextTrimming.CharacterEllipsis };
                ToolTipService.SetToolTip(folder, path);
                var delta = new TextBlock
                {
                    Style = (Style)Application.Current.Resources["NumbersText"],
                    Text = "+" + ByteFormatter.Format(item.DeltaBytes),
                };
                string exactBytes = item.DeltaBytes.ToString("N0", Loc.FormattingCulture);
                ToolTipService.SetToolTip(delta, Loc.Format($"+{exactBytes} octets", $"+{exactBytes} bytes"));
                Grid.SetColumn(delta, 1);
                row.Children.Add(folder);
                row.Children.Add(delta);
                DiskGrowthRows.Children.Add(row);
            }
        }

        DiskGrowthCoverage.Visibility = canSelect ? Visibility.Visible : Visibility.Collapsed;
        string coverage = Loc.T(
            "Les emplacements système, les exclusions, les liens et les fichiers cloud spéciaux sont ignorés.",
            "System locations, exclusions, links, and special cloud files are skipped.");
        if (result is { SkippedCount: > 0 })
        {
            int count = result.SkippedCount;
            coverage += " " + Loc.Format(
                $"Dossiers écartés sans mesure complète (liens, accès ou limites d’analyse) : {count}.",
                $"Folders skipped without a complete measurement (links, access, or scan limits): {count}.");
        }
        DiskGrowthCoverage.Text = coverage;
    }

    private string DiskGrowthMessage()
    {
        if (Store.IsAllDrives)
            return Loc.T("Choisissez un disque ci-dessus pour comparer ses dossiers.", "Select one drive above to compare its folders.");
        if (!Store.HasActiveDrives) return Store.ScopeStatus;
        if (_growthScan is { IsCancellationRequested: true })
            return Loc.T("Annulation de l’analyse…", "Cancelling folder scan…");
        if (_growthScan is not null)
            return Loc.T("Mesure des dossiers en cours…", "Measuring folders…");
        if (_growthNotice == GrowthNotice.Cancelled)
            return Loc.T("Analyse annulée. Toute référence enregistrée est conservée.", "Scan cancelled. Any saved baseline was kept.");
        if (_growthNotice == GrowthNotice.Failed)
            return Loc.T("L’analyse ou l’enregistrement a échoué. Toute référence enregistrée est conservée.",
                "Scanning or saving failed. Any saved baseline was kept.");
        if (_growthResult is not { } result)
            return Loc.T("Lancez une analyse pour enregistrer une référence ou comparer avec la dernière analyse.",
                "Scan to save a baseline or compare with the last scan.");

        string scanned = GrowthTime(result.ScannedAt);
        return result.Status switch
        {
            DiskGrowthStatus.RootLimitReached => Loc.T(
                "La racine du disque dépasse la limite d’analyse. Toute référence enregistrée est conservée.",
                "The drive root exceeds the scan limit. Any saved baseline was kept."),
            DiskGrowthStatus.NoMeasuredFolders => Loc.T(
                "Aucun dossier n’a pu être mesuré entièrement. Toute référence enregistrée est conservée.",
                "No folders could be measured completely. Any saved baseline was kept."),
            DiskGrowthStatus.NoComparableFolders => Loc.T(
                "Aucun dossier comparable. La référence enregistrée est conservée.",
                "No comparable folders. The saved baseline was kept."),
            DiskGrowthStatus.ScopeChanged => Loc.Format(
                $"Nouvelle référence pour ce périmètre enregistrée le {scanned}.",
                $"A new baseline for this scope was saved on {scanned}."),
            DiskGrowthStatus.BaselineSaved => Loc.Format(
                $"Référence enregistrée le {scanned}. Relancez l’analyse plus tard pour comparer.",
                $"Baseline saved on {scanned}. Scan again later to compare."),
            _ => GrowthComparisonMessage(result, scanned)
        };
    }

    private static string GrowthComparisonMessage(DiskGrowthResult result, string scanned)
    {
        int compared = result.ComparedCount;
        string heading = result.Growth.Count == 0
            ? Loc.T("Aucune croissance relevée.", "No growth found.")
            : Loc.T("Dossiers ayant le plus grandi.", "Folders with the most growth.");
        if (result.PreviousAt is not { } previous)
            return heading + " " + Loc.Format(
                $"Dossiers comparés : {compared} · analysés le {scanned} · les dates de référence peuvent différer",
                $"Folders compared: {compared} · scanned {scanned} · reference times may differ");
        string before = GrowthTime(previous);
        return heading + " " + Loc.Format(
            $"Dossiers comparés : {compared} · {before} → {scanned}",
            $"Folders compared: {compared} · {before} → {scanned}");
    }

    private static string GrowthTime(DateTimeOffset time) => time.ToLocalTime().ToString("G", Loc.FormattingCulture);
}
