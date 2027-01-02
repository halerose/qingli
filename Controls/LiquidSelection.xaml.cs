using System.Diagnostics;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Microsoft.UI.Xaml.Controls.Primitives;

namespace PurgeWin.Controls;

public enum LiquidKind { Segment, Navigation }

/// A single selection surface in the same scrolling space as the controls it follows.
public sealed partial class LiquidSelection : UserControl
{
    internal const double PointerReflectionOpacity = .65;
    private const double NavigationMarkerHeight = 34;
    private FrameworkElement? _target;
    private Rect _from, _current, _end;
    private (double Stretch, double Shift, double Extra) _shape, _initialShape;
    private long _start;
    private bool _moving;
    private bool _useSolidSegment;
    private bool _useHeaderSolid;
    private readonly BezierSegment[] _curves;
    private long _pressToken;

    public LiquidKind Kind { get; set; }

    internal bool UseSolidSegment
    {
        get => _useSolidSegment;
        set
        {
            if (_useSolidSegment == value) return;
            _useSolidSegment = value;
            ApplySelectionStyle();
        }
    }

    internal bool UseHeaderSolid
    {
        get => _useHeaderSolid;
        set
        {
            if (_useHeaderSolid == value) return;
            _useHeaderSolid = value;
            ApplySelectionStyle();
        }
    }

    private Windows.UI.Text.FontWeight SelectedFontWeight => UseSolidSegment ? FontWeights.Medium : FontWeights.SemiBold;

    public LiquidSelection()
    {
        InitializeComponent();
        _pressHandler = OnPointerDown;
        _moveHandler = OnPointerMoved;
        _curves = Outline.Segments.Cast<BezierSegment>().ToArray();
        Loaded += OnLoaded;
        SizeChanged += (_, _) => Align(false);
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdated;
        LayoutUpdated += OnLayoutUpdated;
        ApplySelectionStyle();
        Align(false);
        if (DispatcherQueue is { } queue)
        {
            queue.TryEnqueue(() =>
            {
                if (IsLoaded && !_moving) Align(false);
            });
        }
    }

    private void ApplySelectionStyle()
    {
        string markerStyle = Kind == LiquidKind.Navigation ? "NavigationLens"
            : UseHeaderSolid ? "HeaderSolidSegmentLens"
            : UseSolidSegment ? "SolidSegmentLens" : "SegmentLens";
        Marker.Style = (Style)Resources[markerStyle];
        Transfer.Style = (Style)Resources[UseHeaderSolid ? "HeaderSolidSegmentTransfer"
            : UseSolidSegment ? "SolidSegmentTransfer" : "SegmentTransfer"];
        Reflection.Opacity = 0;
        if (_target is Button { Content: string } selected) selected.FontWeight = SelectedFontWeight;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        LayoutUpdated -= OnLayoutUpdated;
        TrackItems(null);
        TrackScroll(null);
        ResetSurface();
        if (DispatcherQueue is { } queue)
        {
            queue.TryEnqueue(() =>
            {
                if (!IsLoaded) return;
                LayoutUpdated -= OnLayoutUpdated;
                LayoutUpdated += OnLayoutUpdated;
                RefreshSelection();
            });
        }
    }

    private void OnLayoutUpdated(object? sender, object e)
    {
        if (!IsLoaded || _target is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 }) return;
        if (SameRect(TargetBounds(_target), _end))
        {
            if (!_moving && Marker.Opacity < 0.99) Settle();
            return;
        }
        Align(false);
    }

    internal void RefreshSelection()
    {
        ApplySelectionStyle();
        if (!IsLoaded) return;
        if (_target is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 }) return;
        HideHover();
        if (_moving) Stop();
        _from = _current = _end = default;
        Marker.Opacity = 0;
        Marker.Clip = null;
        Transfer.Visibility = Visibility.Collapsed;
        Align(false);
        if (DispatcherQueue is { } queue)
        {
            queue.TryEnqueue(() =>
            {
                if (!IsLoaded || _moving) return;
                if (_end.Width <= 0 || Marker.Opacity < 0.99) Align(false);
            });
        }
    }

    private static bool SameRect(Rect a, Rect b) =>
        Math.Abs(a.X - b.X) < 0.25 && Math.Abs(a.Y - b.Y) < 0.25
        && Math.Abs(a.Width - b.Width) < 0.25 && Math.Abs(a.Height - b.Height) < 0.25;

#if PURGE_UX_TEST
    internal bool TestMoving => _moving;
#endif

    private void FollowPointer(object sender, PointerRoutedEventArgs args)
    {
        if (UseSolidSegment || _moving || !LiquidMotion.Enabled || _end.Width <= 0) return;
        var point = args.GetCurrentPoint(_target).Position;
        Light.Center = Light.GradientOrigin = new Point(
            Math.Clamp(point.X / _end.Width, 0, 1), Math.Clamp(point.Y / _end.Height, 0, 1));
        Reflection.Opacity = PointerReflectionOpacity;
    }

    private void ClearReflection(object sender, PointerRoutedEventArgs args) => Reflection.Opacity = 0;

    public void Select(FrameworkElement? target)
    {
        if (_target == target) return;
        bool changesNavigationGroup = Kind == LiquidKind.Navigation && _target is not null && target is not null
            && VisualTreeHelper.GetParent(_target) != VisualTreeHelper.GetParent(target);
        if (_target is Button { Content: string } previous)
            previous.FontWeight = FontWeights.Normal;
        if (target is Button { Content: string } selected)
            selected.FontWeight = SelectedFontWeight;
        if (_target != null)
        {
            if (_target is Button previousButton)
                previousButton.UnregisterPropertyChangedCallback(ButtonBase.IsPressedProperty, _pressToken);
            _target.Loaded -= TargetLoaded;
            _target.SizeChanged -= TargetResized;
            _target.PointerMoved -= FollowPointer;
            _target.PointerExited -= ClearReflection;
        }
        Reflection.Opacity = 0;
        HideHover();
        _target = target;
        if (target == null)
        {
            TrackScroll(null);
            ResetSurface();
            return;
        }
        if (target is Button button)
            _pressToken = button.RegisterPropertyChangedCallback(ButtonBase.IsPressedProperty, PressChanged);
        target.Loaded += TargetLoaded;
        target.SizeChanged += TargetResized;
        target.PointerMoved += FollowPointer;
        target.PointerExited += ClearReflection;
        if (changesNavigationGroup) ResetSurface();
        Align(!changesNavigationGroup);
    }

    private void PressChanged(DependencyObject sender, DependencyProperty property)
    {
        if (sender is not Button button || !IsLoaded) return;
        LiquidMotion.Scale(Marker, button.IsPressed ? .96f : 1, button.IsPressed ? 115 : 220,
            button.IsPressed ? 0 : 1.016f);
    }

    private void TargetLoaded(object sender, RoutedEventArgs e) => Align(true);
    private void TargetResized(object sender, SizeChangedEventArgs e) => Align(e.PreviousSize.Width == 0);

    private void Align(bool animate)
    {
        if (!IsLoaded || _target is not { IsLoaded: true, ActualWidth: > 0, ActualHeight: > 0 }) return;
        TrackScroll(_target);
        TrackItems(VisualTreeHelper.GetParent(this) as Panel);
        Move(TargetBounds(_target), animate);
        ApplyClip(_current);
    }

    private Rect TargetBounds(FrameworkElement target)
    {
        var point = target.TransformToVisual(this).TransformPoint(default);
        double height = Kind == LiquidKind.Navigation ? Math.Min(NavigationMarkerHeight, target.ActualHeight) : target.ActualHeight;
        return new Rect(point.X, point.Y + (target.ActualHeight - height) / 2, target.ActualWidth, height);
    }

    private void ApplyClip(Rect presented)
    {
        if (_target is null || _scroll is null || presented.Width <= 0 || presented.Height <= 0)
        {
            Marker.Clip = null;
            Marker.Visibility = Visibility.Visible;
            return;
        }
        double viewWidth = _scroll.ViewportWidth > 0 ? _scroll.ViewportWidth : _scroll.ActualWidth;
        double viewHeight = _scroll.ViewportHeight > 0 ? _scroll.ViewportHeight : _scroll.ActualHeight;
        if (viewWidth <= 0 || viewHeight <= 0)
        {
            Marker.Clip = null;
            Marker.Visibility = Visibility.Visible;
            return;
        }
        var viewport = _scroll.TransformToVisual(this).TransformBounds(new Rect(0, 0, viewWidth, viewHeight));
        double left = Math.Max(presented.X, viewport.X);
        double top = Math.Max(presented.Y, viewport.Y);
        double right = Math.Min(presented.X + presented.Width, viewport.X + viewport.Width);
        double bottom = Math.Min(presented.Y + presented.Height, viewport.Y + viewport.Height);
        if (right <= left + 0.01 || bottom <= top + 0.01)
        {
            Marker.Clip = null;
            Marker.Visibility = Visibility.Collapsed;
            return;
        }
        Marker.Visibility = Visibility.Visible;
        if (left <= presented.X + 0.01 && top <= presented.Y + 0.01
            && right >= presented.X + presented.Width - 0.01
            && bottom >= presented.Y + presented.Height - 0.01)
        {
            Marker.Clip = null;
            return;
        }
        // The marker is translated and scaled from its layout bounds to the
        // presented rectangle, so convert the visible screen rect into local
        // marker coordinates before clipping.
        double scaleX = Marker.Width > 0 ? presented.Width / Marker.Width : 1;
        double scaleY = Marker.Height > 0 ? presented.Height / Marker.Height : 1;
        if (scaleX <= 0 || scaleY <= 0)
        {
            Marker.Clip = null;
            return;
        }
        Marker.Clip = new RectangleGeometry
        {
            Rect = new Rect((left - presented.X) / scaleX, (top - presented.Y) / scaleY,
                (right - left) / scaleX, (bottom - top) / scaleY)
        };
    }

    private void Move(Rect box, bool animate)
    {
        if (SameRect(box, _end))
        {
            if (!_moving && Marker.Opacity < 0.99) Settle();
            return;
        }
        _end = box;
        Marker.Width = box.Width;
        Marker.Height = box.Height;
        Marker.CornerRadius = new CornerRadius(Kind == LiquidKind.Navigation ? 10 : Math.Min(box.Width, box.Height) / 2);
        // A count or font-weight change can resize a tab during the transfer.
        if (_moving && !animate)
        {
            // Keep scrolling and layout changes continuous by restarting from
            // the rectangle currently on screen toward the moved target.
            _from = _current;
            _initialShape = _shape;
            _start = Stopwatch.GetTimestamp();
            Place(_current);
            return;
        }
        _from = _current;
        _initialShape = _shape;
        if (!animate || _from.Width == 0 || !LiquidMotion.Enabled)
        {
            Settle();
            return;
        }

        // Retarget an interrupted animation from the last displayed position.
        if (Kind == LiquidKind.Segment)
        {
            Marker.Opacity = 0;
            Transfer.Visibility = Visibility.Visible;
        }
        _start = Stopwatch.GetTimestamp();
        if (!_moving) CompositionTarget.Rendering += Render;
        _moving = true;
        Render(null, null);
    }

    private void Render(object? sender, object? args)
    {
        if (!_moving) return;
        double duration = Kind == LiquidKind.Navigation ? 360 : 440;
        double t = Stopwatch.GetElapsedTime(_start).TotalMilliseconds / duration;
        if (t >= 1 || !LiquidMotion.Enabled)
        {
            Settle();
            return;
        }
        if (Kind == LiquidKind.Navigation) Glide(t);
        else Morph(t);
        ApplyClip(_current);
    }

    private void Stop()
    {
        if (_moving) CompositionTarget.Rendering -= Render;
        _moving = false;
        _shape = default;
    }

    private void ResetSurface()
    {
        Stop();
        _current = _end = default;
        Reflection.Opacity = 0;
        Transfer.Visibility = Visibility.Collapsed;
        Marker.Clip = null;
        Marker.Visibility = Visibility.Visible;
        Marker.Opacity = 0;
    }

    private void Settle()
    {
        Stop();
        Transfer.Visibility = Visibility.Collapsed;
        Place(_end);
        Marker.Opacity = 1;
        ApplyClip(_end);
    }

    private void Place(Rect box)
    {
        _current = box;
        Position.TranslateX = box.X;
        Position.TranslateY = box.Y;
        Position.ScaleX = box.Width / _end.Width;
        Position.ScaleY = box.Height / _end.Height;
    }

    private static double CenterX(Rect r) => r.X + r.Width / 2;
    private static double CenterY(Rect r) => r.Y + r.Height / 2;
    private static double Mix(double a, double b, double f) => a + (b - a) * f;

    private static double Smooth(double t) => LiquidEasing.Smooth(t);

    // One small, distance-limited overshoot, with the lens kept intact.
    private void Glide(double t)
    {
        double dx = CenterX(_end) - CenterX(_from), dy = CenterY(_end) - CenterY(_from);
        double glide = 1 - Math.Pow(1 - Math.Min(1, t / .72), 3);
        double bounce = Math.Sin(Math.PI * Smooth((t - .34) / .66));
        double progress = glide + Math.Min(.055, 3 / Math.Max(1, Math.Sqrt(dx * dx + dy * dy))) * bounce;
        double w = Mix(_from.Width, _end.Width, glide) * (1 + Math.Min(.052, 3 / _end.Width) * bounce);
        double h = Mix(_from.Height, _end.Height, glide) * (1 + .065 * bounce);
        Place(new Rect(CenterX(_from) + dx * progress - w / 2, CenterY(_from) + dy * progress - h / 2, w, h));
    }

    // The front edge leads, the tail catches up. A single unbroken perimeter
    // keeps the translucent fill uniform, including during a rapid reversal.
    private void Morph(double t)
    {
        double dx = CenterX(_end) - CenterX(_from);
        double f = Smooth(t / .91);
        double h = Mix(_from.Height, _end.Height, f);
        // Preserve the waist and both end caps on reversal. Keep extra width
        // separate so repeated clicks cannot stretch the surface indefinitely.
        double lead = Smooth(t / .36);
        double tail = 1 - Smooth((t - .55) / .43);
        double stretch = Mix(_initialShape.Stretch, Math.Min(1, Math.Abs(dx) / h), lead) * tail;
        double shift = Mix(_initialShape.Shift, Math.Clamp(dx / h, -1, 1) * (1 - 2 * f) * .23, lead) * tail;
        double extra = Mix(_initialShape.Extra, Math.Min(h * 1.15, Math.Abs(dx) * .28), lead) * tail;
        _shape = (stretch, shift, extra);
        double w = Mix(_from.Width - _initialShape.Extra, _end.Width, f) + extra;
        double x = CenterX(_from) + dx * f - w / 2;
        double y = Mix(CenterY(_from), CenterY(_end), f);
        _current = new Rect(x, y - h / 2, w, h);
        TransferPosition.X = x + .5;
        TransferPosition.Y = y;
        double r = (h - 1) / 2;
        double left = r * (1 - Math.Max(0, shift)), right = r * (1 + Math.Min(0, shift));
        double waist = r * (1 - .36 * stretch);
        double end = w - 1, mid = end / 2;
        double a = (mid - left) * .48, b = (mid - right) * .48;
        const double k = .55228475; // quarter-circle cubic handles
        Outline.StartPoint = default;
        Curve(0, 0, -k*left, (1-k)*left, -left, left, -left);
        Curve(1, left+a, -left, mid-a, -waist, mid, -waist);
        Curve(2, mid+b, -waist, end-right-b, -right, end-right, -right);
        Curve(3, end-(1-k)*right, -right, end, -k*right, end, 0);
        Curve(4, end, k*right, end-(1-k)*right, right, end-right, right);
        Curve(5, end-right-b, right, mid+b, waist, mid, waist);
        Curve(6, mid-a, waist, left+a, left, left, left);
        Curve(7, (1-k)*left, left, 0, k*left, 0, 0);
    }

    private void Curve(int index, double x1, double y1, double x2, double y2, double x3, double y3)
    {
        var segment = _curves[index];
        segment.Point1 = new Point(x1, y1);
        segment.Point2 = new Point(x2, y2);
        segment.Point3 = new Point(x3, y3);
    }
}
