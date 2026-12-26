using System.Diagnostics;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace PurgeWin.Controls;

public sealed partial class LiquidSelection
{
    private readonly PointerEventHandler _pressHandler;
    private readonly PointerEventHandler _moveHandler;
    private Panel? _items;
    private ScrollViewer? _scroll;
    private Button? _hovered;
    private Rect _hoverFrom, _hoverTo;
    private long _hoverStart;
    private bool _tracking;
    private double _hoverOpacity;

    // Listen on the row container so rebuilding drive buttons never leaves
    // pointer handlers on the old controls.
    private void TrackItems(Panel? panel)
    {
        if (_items == panel) return;
        HideHover();
        if (_items != null)
        {
            _items.RemoveHandler(PointerMovedEvent, _moveHandler);
            _items.PointerExited -= OnPointerLeft;
            _items.RemoveHandler(PointerPressedEvent, _pressHandler);
        }
        _items = panel;
        if (panel == null) return;
        panel.AddHandler(PointerMovedEvent, _moveHandler, true);
        panel.PointerExited += OnPointerLeft;
        panel.AddHandler(PointerPressedEvent, _pressHandler, true);
    }

    private void TrackScroll(FrameworkElement? target)
    {
        ScrollViewer? scroll = null;
        for (var parent = target is null ? null : VisualTreeHelper.GetParent(target);
             parent != null; parent = VisualTreeHelper.GetParent(parent))
            if (parent is ScrollViewer found)
            {
                scroll = found;
                break;
            }
        if (_scroll == scroll) return;
        if (_scroll != null)
        {
            _scroll.ViewChanged -= Scrolled;
            _scroll.SizeChanged -= ScrolledLayout;
        }
        _scroll = scroll;
        if (_scroll != null)
        {
            _scroll.ViewChanged += Scrolled;
            _scroll.SizeChanged += ScrolledLayout;
        }
    }

    private void Scrolled(object? sender, ScrollViewerViewChangedEventArgs e) => RealignAfterScroll();
    private void ScrolledLayout(object sender, SizeChangedEventArgs e) => RealignAfterScroll();
    private void RealignAfterScroll()
    {
        HideHover();
        Align(false);
    }
    private void OnPointerDown(object sender, PointerRoutedEventArgs e) => HideHover();

    private void OnPointerLeft(object sender, PointerRoutedEventArgs e)
    {
        if (_hovered == null) return;
        _hovered = null;
        StartHover();
    }

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (e.Pointer.PointerDeviceType != PointerDeviceType.Mouse || e.Pointer.IsInContact || _moving)
        {
            HideHover();
            return;
        }

        var hit = e.OriginalSource as DependencyObject;
        while (hit != null && hit != _items && hit is not Button)
            hit = VisualTreeHelper.GetParent(hit);
        HoverButton(hit as Button);
    }

    private void HoverButton(Button? button)
    {
        if (button is not { IsEnabled: true } || button == _target)
        {
            HideHover();
            return;
        }
        if (button == _hovered) return;
        var p = button.TransformToVisual(this).TransformPoint(default);
        _hoverTo = new Rect(p.X, p.Y, button.ActualWidth, button.ActualHeight);
        _hoverFrom = Hover.Opacity == 0 ? _hoverTo : new Rect(HoverPosition.X, HoverPosition.Y, Hover.Width, Hover.Height);
        _hovered = button;
        StartHover();
    }

    private void StartHover()
    {
        _hoverOpacity = Hover.Opacity;
        _hoverStart = Stopwatch.GetTimestamp();
        if (!_tracking) CompositionTarget.Rendering += SlideHover;
        _tracking = true;
        SlideHover(null, null);
    }

    private void SlideHover(object? sender, object? args)
    {
        double elapsed = Stopwatch.GetElapsedTime(_hoverStart).TotalMilliseconds;
        if (_hovered == null)
        {
            double fade = LiquidMotion.Enabled ? Smooth(elapsed / 110) : 1;
            Hover.Opacity = _hoverOpacity * (1 - fade);
            if (fade >= 1) StopHover();
            return;
        }
        double t = LiquidMotion.Enabled ? Math.Min(1, elapsed / 210) : 1;
        double f = 1 - Math.Pow(1 - t, 3);
        HoverPosition.X = Mix(_hoverFrom.X, _hoverTo.X, f);
        HoverPosition.Y = Mix(_hoverFrom.Y, _hoverTo.Y, f);
        Hover.Width = Mix(_hoverFrom.Width, _hoverTo.Width, f);
        Hover.Height = Mix(_hoverFrom.Height, _hoverTo.Height, f);
        var box = new Rect(HoverPosition.X, HoverPosition.Y, Hover.Width, Hover.Height);
        box.Intersect(_end);
        // Never paint the hover wash over the selected glass.
        Hover.Opacity = box.Width > 0 && box.Height > 0 ? 0 : Mix(_hoverOpacity, .65, Smooth(t * 1.6));
        if (t >= 1) StopHover();
    }

    private void StopHover()
    {
        if (_tracking) CompositionTarget.Rendering -= SlideHover;
        _tracking = false;
    }

    private void HideHover()
    {
        StopHover();
        _hovered = null;
        Hover.Opacity = 0;
    }
}
