using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using PurgeWin.Models;
using PurgeWin.Services;
using PurgeWin.Theme;
using PurgeWin.Utilities;

namespace PurgeWin.Views;

public sealed partial class OverviewView
{
    private void RebuildDriveButtons()
    {
        if (DrivePillsPanel == null) return;
        DrivePillsPanel.Children.Clear();
        var ink = ThemeBrushes.Get(this, "OverviewInk");
        var muted = ThemeBrushes.Get(this, "OverviewMuted");
        var font = (FontFamily)Application.Current.Resources["SmallUiFont"];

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
            string letter = drive.Name.TrimEnd('\\');
            string volume = drive.IsAllDrives ? drive.DisplayTitle : letter;
            bool showSize = !drive.IsAllDrives && drive.IsAvailable;
            string label = showSize ? $"{volume} {total}" : volume;
            string fullName = !drive.IsAllDrives && !string.IsNullOrWhiteSpace(drive.VolumeLabel)
                ? $"{letter} · {drive.VolumeLabel}"
                : volume;
            var details = drive.IsAvailable
                ? fullName + " · " + Loc.Format($"{used} utilisés · {free} disponibles · {total} au total",
                    $"{used} used · {free} available · {total} total")
                : fullName;

            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            content.Children.Add(new TextBlock
            {
                Text = volume,
                FontFamily = font,
                FontSize = 13,
                FontWeight = drive.IsAllDrives ? FontWeights.Normal : FontWeights.Medium,
                Foreground = drive.IsAvailable ? ink : muted,
                VerticalAlignment = VerticalAlignment.Center
            });
            if (showSize)
            {
                var capacity = new TextBlock
                {
                    Text = total,
                    FontFamily = font,
                    FontSize = 13,
                    Foreground = muted,
                    VerticalAlignment = VerticalAlignment.Center
                };
                Typography.SetNumeralAlignment(capacity, FontNumeralAlignment.Tabular);
                content.Children.Add(capacity);
            }

            var pill = new Button
            {
                Content = content,
                Style = (Style)DrivePillsPanel.Resources["LiquidSegmentButton"],
                Height = 30,
                IsEnabled = !Store.IsCleaning && drive.IsAvailable
            };

            AutomationProperties.SetName(pill, label);
            AutomationProperties.SetHelpText(pill, details);
            AutomationProperties.SetItemStatus(pill, CleanupModeText.SelectionStatus(isActive));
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
