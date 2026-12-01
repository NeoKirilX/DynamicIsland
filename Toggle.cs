using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace DynamicIsland;

/// <summary>
/// Authentic iOS 26 Liquid Glass Toggle Switch (ported from LiquidGlassSwitch):
/// - Wide sleek pill track & thumb proportions (ThumbAspect ~ 1.86).
/// - Velocity- & press-driven refractive glass lens morphing that swells smoothly past the track height.
/// - Hyperbolic rubber-band over-travel, outer track flex, edge squash/bulge, and velocity stretch.
/// </summary>
public sealed class Toggle : FrameworkElement
{
    const double KnobInset = 2.0, KnobAspect = 104.0 / 56.0;
    const double GlassWider = 0.21, GlassTaller = 0.285;
    const double DragThreshold = 3.5;
    const double LensZoom = 0.34, LensZoomTaller = 1.10;
    const double RimThickness = 0.9;
    const double SettledShare = 0.14;
    const double ShadowLayers = 3, ShadowSpread = 0.65, PressedShadowSpread = 1.5;
    const double ShadowDrop = 0.65, PressedShadowDrop = 1.1, ShadowAlpha = 0.12, PressedShadowAlpha = 0.06;
    static readonly TimeSpan ShortestPress = TimeSpan.FromMilliseconds(140);

    static readonly Color OffColor = Color.FromArgb(196, 95, 98, 108);
    static readonly Color OnColor = Color.FromArgb(242, 52, 202, 92);
    static readonly DependencyPropertyDescriptor RowPressed =
        DependencyPropertyDescriptor.FromProperty(ButtonBase.IsPressedProperty, typeof(ButtonBase));

    readonly Spring _share = new(0, 220, 22);
    readonly Spring _glassMode = new(0, 220, 24);
    readonly Spring _trackGreen = new(0, 180, 22);
    readonly Spring _trackFlex = new(0, 260, 24);
    readonly FrameLoop _loop;
    ButtonBase? _row;
    bool _on, _down, _dragging, _held;
    long _pressedAt;
    double _downX, _downShare, _pressGlow;

    public Toggle()
    {
        _loop = new FrameLoop(Advance);
        Loaded += (_, _) => AttachToRow();
    }

    public void Set(bool on, bool animate)
    {
        _on = on;
        if (_dragging) return;
        if (animate)
        {
            _share.Tune(220, 22);
            _share.Target = on ? 1 : 0;
            _trackGreen.Target = on ? 1 : 0;
            _loop.Start();
        }
        else
        {
            _share.Snap(on ? 1 : 0);
            _trackGreen.Snap(on ? 1 : 0);
            _glassMode.Snap(0);
            _trackFlex.Snap(0);
            InvalidateVisual();
        }
    }

    void AttachToRow()
    {
        if (_row != null) return;
        for (DependencyObject? node = VisualTreeHelper.GetParent(this); node != null; node = VisualTreeHelper.GetParent(node))
        {
            if (node is not ButtonBase row) continue;
            _row = row;
            RowPressed.AddValueChanged(row, OnRowPressedChanged);
            row.PreviewMouseLeftButtonDown += OnRowDown;
            row.PreviewMouseMove += OnRowMove;
            row.PreviewMouseLeftButtonUp += OnRowUp;
            row.LostMouseCapture += OnRowLostCapture;
            return;
        }
    }

    void OnRowPressedChanged(object? sender, EventArgs e)
    {
        if (_row!.IsPressed) Press();
        else if (!_dragging) _held = false;
    }

    void OnRowDown(object sender, MouseButtonEventArgs e)
    {
        _down = true;
        _dragging = false;
        _downX = e.GetPosition(this).X;
        _downShare = _share.Value;
        Press();
    }

    void OnRowMove(object sender, MouseEventArgs e)
    {
        if (!_down || e.LeftButton != MouseButtonState.Pressed) return;

        double dx = e.GetPosition(this).X - _downX;
        if (!_dragging)
        {
            if (Math.Abs(dx) < DragThreshold) return;
            _dragging = true;
            _held = true;
            _share.Tune(560, 38);
        }

        double rawT = _downShare + dx / Travel();
        // Smooth hyperbolic iOS rubber-banding when yanked past [0, 1]
        if (rawT < 0)
        {
            double over = -rawT;
            rawT = -(over * 0.58) / (1 + over * 0.75);
        }
        else if (rawT > 1)
        {
            double over = rawT - 1;
            rawT = 1 + (over * 0.58) / (1 + over * 0.75);
        }

        _share.Target = Math.Clamp(rawT, -0.55, 1.55);
        _loop.Start();
    }

    void OnRowUp(object sender, MouseButtonEventArgs e)
    {
        _down = false;
        if (!_dragging) return;

        e.Handled = true;
        bool on = _share.Value >= 0.5;
        EndDrag();
        _row!.ReleaseMouseCapture();
        if (on != _on) _row.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, _row));
        Set(_on, true);
    }

    void OnRowLostCapture(object sender, MouseEventArgs e)
    {
        _down = false;
        if (!_dragging) return;
        EndDrag();
        Set(_on, true);
    }

    void EndDrag()
    {
        _dragging = false;
        _held = false;
        _share.Tune(220, 22);
    }

    double Travel() => Math.Max(1, ActualWidth - KnobInset * 2 - (ActualHeight - KnobInset * 2) * KnobAspect);

    void Press()
    {
        _held = true;
        _pressedAt = Stopwatch.GetTimestamp();
        _loop.Start();
    }

    bool Advance(double dt)
    {
        bool settled = Math.Abs(_share.Value - _share.Target) < SettledShare;
        bool activeHold = _held && (_dragging || Stopwatch.GetElapsedTime(_pressedAt) < ShortestPress || (_row?.IsPressed ?? false));
        if (!_dragging && !_held && settled && Stopwatch.GetElapsedTime(_pressedAt) >= ShortestPress)
        {
            // let springs relax back to rest
        }

        bool moving = _share.Advance(dt);

        double effectiveOn = Math.Clamp(_share.Value, 0, 1);
        _trackGreen.Target = effectiveOn > 0.5 ? 1 : 0;
        moving |= _trackGreen.Advance(dt);

        // Continuous, flicker-free glass mode driven by drag/hold, velocity, distance from rest, and edge rubber-band
        double speedNorm = Math.Clamp(Math.Abs(_share.Velocity) * 0.38, 0, 1);
        double distFromRest = _dragging ? 0 : Math.Clamp(Math.Abs((_on ? 1 : 0) - _share.Value) * 1.35, 0, 1);
        double edgeOver = _share.Value < 0 ? -_share.Value : (_share.Value > 1 ? _share.Value - 1 : 0);
        double targetGlass = (activeHold || _dragging) ? 1.0 : Math.Clamp(Math.Max(speedNorm, Math.Max(distFromRest, edgeOver * 2.5)), 0, 1);

        _glassMode.Target = targetGlass;
        moving |= _glassMode.Advance(dt);

        double trackPull = _share.Value < 0 ? _share.Value : (_share.Value > 1 ? _share.Value - 1 : 0);
        _trackFlex.Target = Math.Clamp(trackPull * 4.5, -2.5, 2.5);
        moving |= _trackFlex.Advance(dt);

        double glowTarget = (activeHold || _dragging) ? 1 : 0;
        _pressGlow += (glowTarget - _pressGlow) * (1 - Math.Exp(-18 * dt));
        if (Math.Abs(_pressGlow - glowTarget) > 0.005) moving = true;

        InvalidateVisual();
        return moving || _dragging || _held || _glassMode.Value > 0.005;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double glass = Math.Clamp(_glassMode.Value, 0, 1);
        double green = Math.Clamp(_trackGreen.Value, 0, 1);
        double t = _share.Value;
        double flex = _trackFlex.Value;

        // Track flex geometry
        double trackLeft = flex * 0.45 - Math.Abs(flex) * 0.35;
        double trackTop = Math.Abs(flex) * 0.12;
        double trackW = w + Math.Abs(flex) * 0.70;
        double trackH = h - Math.Abs(flex) * 0.24;
        var trackRect = new Rect(trackLeft, trackTop, trackW, trackH);
        var track = new RectangleGeometry(trackRect, trackH / 2, trackH / 2);

        Color trackCol = Mix(OffColor, OnColor, green);
        var trackBrush = new SolidColorBrush(trackCol);
        var trackRimPen = new Pen(new SolidColorBrush(Color.FromArgb(56, 255, 255, 255)), 1.0);

        // Thumb resting dimensions & travel
        double restH = h - KnobInset * 2;
        double restW = Math.Min(restH * KnobAspect, w * 0.60);
        double baseW = Lerp(restW, restW * (1 + GlassWider), glass);
        double baseH = Lerp(restH, restH * (1 + GlassTaller), glass);

        // Edge squash & velocity stretch
        double edgeOver = t < 0 ? -t : (t > 1 ? t - 1 : 0);
        double squash = Math.Clamp(edgeOver * 0.52, 0, 0.24);
        double velStretch = Math.Clamp(Math.Abs(_share.Velocity) * 0.022, 0, 0.14);

        double knobW = baseW * (1 - squash + velStretch * 0.45);
        double knobH = baseH * (1 + squash * 0.60 - velStretch * 0.25);

        double thumbCx = KnobInset + restW / 2 + (w - KnobInset * 2 - restW) * t;
        double thumbCy = h / 2;
        var knobRect = new Rect(thumbCx - knobW / 2, thumbCy - knobH / 2, knobW, knobH);
        var knob = new RectangleGeometry(knobRect, knobH / 2, knobH / 2);

        // 1. Track fill + rim (exclude swollen glass region when transparent)
        dc.DrawGeometry(trackBrush, trackRimPen, track);

        // 2. Drop shadow beneath thumb
        DrawShadow(dc, knobRect, knob, glass);

        // 3. Inside Glass Thumb: magnified refracted track + dispersive caustic fringe + pearlescent body
        dc.PushClip(knob);

        if (glass > 0.01)
        {
            double zoom = 1 + LensZoom * glass;
            dc.PushTransform(new ScaleTransform(zoom, zoom * LensZoomTaller, thumbCx, thumbCy));
            dc.DrawGeometry(trackBrush, trackRimPen, track);
            dc.Pop();

            // Subtle chromatic refraction edge tint when swollen as pure Liquid Glass
            if (glass > 0.08)
            {
                dc.DrawRoundedRectangle(null, new Pen(new SolidColorBrush(Color.FromArgb((byte)(44 * glass), 120, 210, 255)), 1.4),
                    Rect.Inflate(knobRect, -1.2, -1.2), knobRect.Height / 2, knobRect.Height / 2);
            }
        }

        // Pearlescent resting thumb -> fading into transparent frosted glass when active
        double solidMix = Math.Clamp(1.0 - glass * 0.90, 0.10, 1.0);
        var pearlBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
        pearlBrush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(252 * solidMix), 250, 252, 255), 0));
        pearlBrush.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(238 * solidMix), 236, 240, 247), 1));
        dc.DrawRectangle(pearlBrush, null, knobRect);

        // Specular top-left highlight dome & bottom-right caustic bounce
        var specFill = new LinearGradientBrush { StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1) };
        specFill.GradientStops.Add(new GradientStop(White(0.28 + 0.34 * glass), 0));
        specFill.GradientStops.Add(new GradientStop(White(0.02), 0.45));
        specFill.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(255 * (0.08 + 0.16 * glass)), 225, 242, 255), 1));
        dc.DrawRectangle(specFill, null, knobRect);

        if (_pressGlow > 0.01)
        {
            var glowBrush = new RadialGradientBrush(White(0.16 * _pressGlow), Colors.Transparent);
            dc.DrawRectangle(glowBrush, null, knobRect);
        }

        dc.Pop();

        // 4. Outer glass bevel rim
        var rimBrush = new LinearGradientBrush { StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1) };
        rimBrush.GradientStops.Add(new GradientStop(White(0.45 + 0.48 * glass), 0));
        rimBrush.GradientStops.Add(new GradientStop(White(0.16 + 0.14 * glass), 0.5));
        rimBrush.GradientStops.Add(new GradientStop(White(0.32 + 0.36 * glass), 1));
        Rect rimRect = Rect.Inflate(knobRect, -RimThickness / 2, -RimThickness / 2);
        dc.DrawRoundedRectangle(null, new Pen(rimBrush, RimThickness), rimRect, rimRect.Height / 2, rimRect.Height / 2);
    }

    static void DrawShadow(DrawingContext dc, Rect knobRect, Geometry knob, double glass)
    {
        double spread = ShadowSpread + PressedShadowSpread * glass, drop = ShadowDrop + PressedShadowDrop * glass;
        var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(255 * (ShadowAlpha + PressedShadowAlpha * glass)), 0, 0, 0));
        for (int layer = 1; layer <= ShadowLayers; layer++)
        {
            Rect rect = Rect.Inflate(knobRect, spread * layer, spread * layer);
            rect.Offset(0, drop);
            var halo = new RectangleGeometry(rect, rect.Height / 2, rect.Height / 2);
            dc.DrawGeometry(brush, null, Geometry.Combine(halo, knob, GeometryCombineMode.Exclude, null));
        }
    }

    static double Lerp(double a, double b, double t) => a + (b - a) * t;
    static Color White(double alpha) => Color.FromArgb((byte)Math.Round(255 * Math.Clamp(alpha, 0, 1)), 255, 255, 255);
    static Color Mix(Color from, Color to, double share) => Color.FromArgb(Mix(from.A, to.A, share), Mix(from.R, to.R, share), Mix(from.G, to.G, share), Mix(from.B, to.B, share));
    static byte Mix(byte from, byte to, double share) => (byte)Math.Round(from + (to - from) * share);
}
