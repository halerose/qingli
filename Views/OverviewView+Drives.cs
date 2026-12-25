using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using PurgeWin.Models;
using PurgeWin.Theme;
using PurgeWin.Utilities;

namespace PurgeWin.Views;

public sealed partial class OverviewView
{
    private void RebuildDriveButtons()
    {
        if (DrivePillsPanel == null) return;
        DrivePillsPanel.Children.Clear();

        Button? selected = null;
        var drives = Store.Drives.ToArray();
        foreach (var drive in drives)
        {
            bool isActive = drive.IsAllDrives
                ? Store.IsAllDrives
                : (!Store.IsAllDrives && string.Equals(Store.Settings.SelectedDrive, drive.Key, StringComparison.OrdinalIgnoreCase));

            string used = ByteFormatter.Format(drive.UsedBytes);
            string free = ByteFormatter.Format(drive.FreeBytes);
            string total = ByteFormatter.Format(drive.TotalBytes);
            var label = drive.IsAllDrives || !drive.IsAvailable
                ? drive.DisplayTitle
                : $"{drive.DisplayTitle} · {total}";
            var details = drive.IsAvailable
                ? drive.DisplayTitle + " · " + Loc.Format($"{used} utilisés · {free} disponibles · {total} au total",
                    $"{used} used · {free} available · {total} total")
                : drive.DisplayTitle;

            var foreground = ThemeBrushes.Get(this, isActive ? "OverviewInk" : "OverviewMuted");
            var textBlock = new TextBlock
            {
                Text = label,
                MaxWidth = 156,
                TextTrimming = TextTrimming.CharacterEllipsis,
                FontSize = 12,
                FontWeight = isActive ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                Foreground = foreground,
                VerticalAlignment = VerticalAlignment.Center
            };

            var pill = new Button
            {
                Content = drive.IsAllDrives ? new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 7,
                    Children = { new FontIcon { Glyph = "\uEDA2", FontSize = 14, Foreground = foreground }, textBlock }
                } : textBlock,
                Style = (Style)DrivePillsPanel.Resources["LiquidSegmentButton"],
                IsEnabled = !Store.IsCleaning && drive.IsAvailable
            };

            AutomationProperties.SetName(pill, details);
            var action = drive.IsAllDrives
                ? Loc.T("Analyser et afficher tous les disques", "Scan and show all drives")
                : Loc.T("Afficher uniquement ce disque dans toutes les vues", "Show only this drive in all views");
            ToolTipService.SetToolTip(pill, $"{details}\n{action}");

            pill.Click += (_, _) =>
            {
                Store.SetDrive(drive.Key);
                RebuildDriveButtons();
            };

            DrivePillsPanel.Children.Add(pill);
            if (isActive) selected = pill;
        }
        DriveSelection.Select(selected);
    }
}
