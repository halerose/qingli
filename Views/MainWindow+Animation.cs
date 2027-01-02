using System;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using PurgeWin.Utilities;
using PurgeWin.ViewModels;

namespace PurgeWin.Views;

public sealed partial class MainWindow
{
    private bool _pulsing;

    private void OnMotionSettingsLoaded(object sender, RoutedEventArgs e)
    {
        Controls.LiquidMotion.SettingsChanged += OnMotionSettingsChanged;
        UpdateLogoCleaningState();
        OnThemeUpdated();
    }

    private void OnMotionSettingsUnloaded(object sender, RoutedEventArgs e)
    {
        Controls.LiquidMotion.SettingsChanged -= OnMotionSettingsChanged;
        PulseLogo(false);
    }

    private void OnMotionSettingsChanged() => DispatcherQueue.TryEnqueue(() =>
    {
        if (RootGrid.IsLoaded) UpdateLogoCleaningState();
        OnThemeUpdated();
    });

    private void PulseLogo(bool active)
    {
        if (_pulsing == active) return;
        _pulsing = active;
        var visual = ElementCompositionPreview.GetElementVisual(BrandMark);
        if (!active)
        {
            visual.StopAnimation("Scale");
            visual.Scale = Vector3.One;
            return;
        }

        visual.CenterPoint = new Vector3(12, 12, 0);
        var compositor = visual.Compositor;
        var ease = compositor.CreateCubicBezierEasingFunction(new(.42f, 0), new(.58f, 1));
        var pulse = compositor.CreateVector3KeyFrameAnimation();
        pulse.IterationBehavior = AnimationIterationBehavior.Forever;
        pulse.Duration = TimeSpan.FromSeconds(1.8);
        pulse.InsertKeyFrame(0, Vector3.One);
        pulse.InsertKeyFrame(.5f, new(.93f, .93f, 1), ease);
        pulse.InsertKeyFrame(1, Vector3.One, ease);
        visual.StartAnimation("Scale", pulse);
    }

    private void UpdateLogoCleaningState()
    {
        var store = PurgeStore.Shared;
        bool cleaning = store.IsCleaning;
        PulseLogo((cleaning || store.IsScanning) && Controls.LiquidMotion.Enabled);

        if (cleaning)
        {
            LogoCleaningRing.Visibility = Visibility.Visible;
            LogoCleaningRing.IsActive = true;
            BrandCleanSparkle.Visibility = Visibility.Visible;
            TxtBrandCleaningStatus.Visibility = store.ActiveClean is null ? Visibility.Visible : Visibility.Collapsed;
            TxtBrandCleaningStatus.Text = string.IsNullOrWhiteSpace(store.CleaningLabel)
                ? Loc.T("Nettoyage...", "Cleaning...")
                : store.CleaningLabel;
        }
        else
        {
            LogoCleaningRing.IsActive = false;
            LogoCleaningRing.Visibility = Visibility.Collapsed;
            BrandCleanSparkle.Visibility = Visibility.Collapsed;
            TxtBrandCleaningStatus.Visibility = Visibility.Collapsed;
        }
    }
}
