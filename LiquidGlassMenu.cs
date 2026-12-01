using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DynamicIsland;

/// <summary>
/// Authentic iOS 26 Liquid Glass Menu (single continuous fluid body morph):
/// - Morphs smoothly from the 3-dot/badge trigger orb in the row corner into the full frosted lens menu card.
/// - Stretches viscously along the travel vector with a Goo neck wake back to the anchor orb.
/// - Swells with a radial shockwave overshoot & settles; menu typography wobbles along the shockwave vector.
/// - Refracts and blurs the underlying Settings visual through a glass lens magnification pass.
/// - Fully reversible mid-flight with zero jumps.
/// </summary>
public sealed class LiquidGlassMenu : FrameworkElement
{
    public readonly record struct Option(string Key, string Label, string Badge);

    const double OrbRadius = 15;
    const double CardWidth = 224;
    const double CardHeight = 342;
    const double CardHalfW = CardWidth / 2;
    const double CardHalfH = CardHeight / 2;
    const double CardCornerRadius = 28;
    const double Pad = 12;

    readonly Spring _openProgress = new(0, 160, 19);
    readonly Spring _shockwaveRing = new(0, 240, 18);
    readonly Spring _textJellyX = new(1, 260, 17);
    readonly Spring _textJellyY = new(1, 260, 17);
    readonly FrameLoop _loop;

    readonly List<Option> _options = [];
    string _selectedKey = "ru";
    Point _anchorPos;
    Point _cornerSign = new(1, -1);
    Point _curCenter;
    double _curHalfW = OrbRadius, _curHalfH = OrbRadius, _curRadius = OrbRadius;
    Vector _curStretchDir = new(-1, 1);
    double _curStretch;
    double _lensFactor = 0.25;
    double _pressGlow;
    double _pressScale = 1.0;

    bool _isOpen;
    bool _isPressing;
    Point _pointerPos;
    int _hoveredRow = -1;

    Visual? _underlay;
    VisualBrush? _underlayBrush;
    readonly ContainerVisual _blurHost = new();

    public event Action<string>? OptionSelected;
    public event Action? Dismissed;

    public LiquidGlassMenu()
    {
        _loop = new FrameLoop(Advance);
        Visibility = Visibility.Collapsed;
        IsHitTestVisible = false;
        Cursor = Cursors.Hand;
    }

    public bool IsOpen => _isOpen;

    public void SetOptions(IEnumerable<Option> options, string selectedKey)
    {
        _options.Clear();
        _options.AddRange(options);
        _selectedKey = selectedKey;
        InvalidateVisual();
    }

    public void SetSelectedKey(string key)
    {
        _selectedKey = key;
        InvalidateVisual();
    }

    public void Open(Point anchorInParent, Visual? underlayVisual, string selectedKey)
    {
        _anchorPos = ClampAnchor(anchorInParent);
        _selectedKey = selectedKey;
        if (underlayVisual != null && !ReferenceEquals(_underlay, underlayVisual))
        {
            _underlay = underlayVisual;
            _underlayBrush = new VisualBrush(underlayVisual)
            {
                Stretch = Stretch.None,
                AlignmentX = AlignmentX.Left,
                AlignmentY = AlignmentY.Top,
                ViewboxUnits = BrushMappingMode.Absolute,
            };
        }

        double vw = Math.Max(ActualWidth, CardWidth + Pad * 2);
        double vh = Math.Max(ActualHeight, CardHeight + Pad * 2);
        if (_openProgress.Value < 0.12)
        {
            _cornerSign = new Point(
                _anchorPos.X >= vw * 0.5 ? 1 : -1,
                _anchorPos.Y >= vh * 0.5 ? 1 : -1);
        }

        _isOpen = true;
        _openProgress.Target = 1.0;
        Visibility = Visibility.Visible;
        IsHitTestVisible = true;
        UpdateGeometry(_openProgress.Value);
        _loop.Start();
    }

    public void Close(bool animate = true)
    {
        _isOpen = false;
        _isPressing = false;
        _hoveredRow = -1;
        if (!animate)
        {
            _openProgress.Snap(0);
            _shockwaveRing.Snap(0);
            _textJellyX.Snap(1);
            _textJellyY.Snap(1);
            Visibility = Visibility.Collapsed;
            IsHitTestVisible = false;
            return;
        }
        _openProgress.Target = 0.0;
        _loop.Start();
    }

    Point ClampAnchor(Point anchor)
    {
        double vw = ActualWidth > 1 ? ActualWidth : 386;
        double vh = ActualHeight > 1 ? ActualHeight : 410;
        double pad = OrbRadius + 8;
        return new Point(
            Math.Clamp(anchor.X, pad, Math.Max(pad, vw - pad)),
            Math.Clamp(anchor.Y, pad, Math.Max(pad, vh - pad)));
    }

    Point GetExpandedCenter(Point anchor)
    {
        double vw = ActualWidth > 1 ? ActualWidth : 386;
        double vh = ActualHeight > 1 ? ActualHeight : 410;
        double cx = anchor.X - _cornerSign.X * (CardHalfW - 14);
        double cy = anchor.Y - _cornerSign.Y * (CardHalfH - 14);
        cx = Math.Clamp(cx, CardHalfW + Pad, Math.Max(CardHalfW + Pad, vw - CardHalfW - Pad));
        cy = Math.Clamp(cy, CardHalfH + Pad, Math.Max(CardHalfH + Pad, vh - CardHalfH - Pad));
        return new Point(cx, cy);
    }

    bool Advance(double dt)
    {
        bool moving = false;
        moving |= _openProgress.Advance(dt);

        double pVel = _openProgress.Velocity;
        double shockTarget = Math.Clamp(Math.Abs(pVel) * 0.45, 0, 1.2);
        _shockwaveRing.Target = shockTarget;
        moving |= _shockwaveRing.Advance(dt);

        double stretchFactor = Math.Clamp(pVel * 0.12, -0.3, 0.4);
        _textJellyX.Target = 1.0 - stretchFactor * 0.5;
        _textJellyY.Target = 1.0 + stretchFactor * 0.7;
        moving |= _textJellyX.Advance(dt);
        moving |= _textJellyY.Advance(dt);

        double glowTarget = _isPressing ? 1.0 : 0.0;
        double scaleTarget = _isPressing ? 0.965 : 1.0;
        _pressGlow += (glowTarget - _pressGlow) * (1 - Math.Exp(-18 * dt));
        _pressScale += (scaleTarget - _pressScale) * (1 - Math.Exp(-24 * dt));
        if (Math.Abs(_pressGlow - glowTarget) > 0.005 || Math.Abs(_pressScale - scaleTarget) > 0.002)
            moving = true;

        UpdateGeometry(_openProgress.Value);
        InvalidateVisual();

        if (!_isOpen && _openProgress.Value <= 0.015 && Math.Abs(pVel) < 0.05)
        {
            _openProgress.Snap(0);
            Visibility = Visibility.Collapsed;
            IsHitTestVisible = false;
            Dismissed?.Invoke();
            return false;
        }

        return moving || _isOpen && (_openProgress.Value < 0.999 || Math.Abs(pVel) > 0.01);
    }

    void UpdateGeometry(double rawP)
    {
        double p = Math.Clamp(rawP, 0, 1.15);
        double clampedP = Math.Clamp(p, 0, 1);
        Point expandedCenter = GetExpandedCenter(_anchorPos);

        double travelT = SmoothStep(0.0, 0.65, clampedP);
        _curCenter = new Point(
            Lerp(_anchorPos.X, expandedCenter.X, travelT),
            Lerp(_anchorPos.Y, expandedCenter.Y, travelT));

        double expandT = SmoothStep(0.15, 0.95, clampedP);
        double shock = Math.Max(0, _shockwaveRing.Value) * 0.15;

        Vector travelDir = expandedCenter - _anchorPos;
        if (travelDir.Length > 1) _curStretchDir = travelDir / travelDir.Length;

        double transitBell = Math.Sin(Math.Clamp(clampedP / 0.7, 0, 1) * Math.PI);
        _curStretch = Math.Clamp(transitBell * 0.36 + shock * 0.14, 0, 0.42);

        double baseHw = Lerp(OrbRadius, CardHalfW, expandT);
        double baseHh = Lerp(OrbRadius, CardHalfH, expandT);
        double sx = 1.0 + _curStretch * (Math.Abs(_curStretchDir.X) - Math.Abs(_curStretchDir.Y)) * 0.28;
        double sy = 1.0 / Math.Max(sx, 0.85);

        _curHalfW = Math.Max(OrbRadius * 0.6, baseHw * (1 + shock) * _pressScale * sx);
        _curHalfH = Math.Max(OrbRadius * 0.6, baseHh * (1 + shock) * _pressScale * sy);
        _curRadius = Math.Min(Lerp(OrbRadius, CardCornerRadius, expandT) * _pressScale, Math.Min(_curHalfW, _curHalfH));

        _lensFactor = Math.Clamp(0.22 + (1 - expandT) * 0.78 + _curStretch * 0.35, 0.20, 1.0);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        Point pos = e.GetPosition(this);
        _pointerPos = pos;

        if (!IsInsideMenu(pos))
        {
            Close(true);
            return;
        }

        _isPressing = true;
        UpdateHoveredRow(pos);
        CaptureMouse();
        _loop.Start();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        _pointerPos = e.GetPosition(this);
        UpdateHoveredRow(_pointerPos);
        if (_isOpen) InvalidateVisual();
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left) return;
        e.Handled = true;
        Point pos = e.GetPosition(this);
        _pointerPos = pos;
        _isPressing = false;
        if (IsMouseCaptured) ReleaseMouseCapture();

        UpdateHoveredRow(pos);
        if (_hoveredRow >= 0 && _hoveredRow < _options.Count)
        {
            string picked = _options[_hoveredRow].Key;
            _selectedKey = picked;
            OptionSelected?.Invoke(picked);
            Close(true);
        }
        else if (!IsInsideMenu(pos))
        {
            Close(true);
        }
        _loop.Start();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        _hoveredRow = -1;
        if (_isOpen) InvalidateVisual();
    }

    bool IsInsideMenu(Point pos)
    {
        var rect = new Rect(_curCenter.X - _curHalfW - 8, _curCenter.Y - _curHalfH - 8, _curHalfW * 2 + 16, _curHalfH * 2 + 16);
        return rect.Contains(pos);
    }

    void UpdateHoveredRow(Point pos)
    {
        if (!_isOpen || _openProgress.Value < 0.72 || _options.Count == 0)
        {
            _hoveredRow = -1;
            return;
        }

        double relX = pos.X - _curCenter.X;
        double relY = pos.Y - _curCenter.Y;
        if (Math.Abs(relX) > CardHalfW - 8 || Math.Abs(relY) > CardHalfH - 10)
        {
            _hoveredRow = -1;
            return;
        }

        double topY = -CardHalfH + 14;
        double rowH = (CardHeight - 28) / _options.Count;
        int idx = (int)Math.Floor((relY - topY) / rowH);
        _hoveredRow = idx >= 0 && idx < _options.Count ? idx : -1;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        if (w <= 0 || h <= 0) return;

        double p = Math.Clamp(_openProgress.Value, 0, 1);
        if (p <= 0.005 && !_isOpen) return;

        // Subtle dimmer behind the floating glass menu
        double expandT = SmoothStep(0.15, 0.95, p);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb((byte)(255 * 0.28 * expandT), 0, 0, 0)), null, new Rect(0, 0, w, h));

        var mainRect = new Rect(_curCenter.X - _curHalfW, _curCenter.Y - _curHalfH, _curHalfW * 2, _curHalfH * 2);
        Geometry glassBody = Squircle.Of(mainRect, _curRadius);

        // Liquid wake tendon pulling back toward trigger orb during travel
        double transitBell = Math.Sin(Math.Clamp(p / 0.75, 0, 1) * Math.PI);
        double wakeR = Lerp(0, OrbRadius * 0.88, transitBell);
        if (wakeR > 2.5)
        {
            double dist = (_curCenter - _anchorPos).Length;
            if (dist > 4)
            {
                var wakeCircle = new EllipseGeometry(_anchorPos, wakeR, wakeR);
                glassBody = Goo.Union(glassBody, wakeCircle);
                double bodyR = Math.Min(_curRadius, Math.Min(_curHalfW, _curHalfH));
                Geometry? neck = Goo.Neck(_curCenter, Math.Max(bodyR * 0.55, OrbRadius), _anchorPos, wakeR, 42);
                if (neck != null) glassBody = Goo.Union(glassBody, neck);
            }
        }

        // Layered soft ambient drop shadow
        for (int layer = 1; layer <= 3; layer++)
        {
            Rect sRect = mainRect;
            sRect.Inflate(layer * 3.5, layer * 3.5);
            sRect.Offset(0, layer * 3.0);
            dc.DrawGeometry(new SolidColorBrush(Color.FromArgb((byte)(255 * 0.14 * (0.4 + 0.6 * expandT)), 0, 0, 0)), null, Squircle.Of(sRect, _curRadius + layer * 2));
        }

        // Clip to the liquid glass morphing contour
        dc.PushClip(glassBody);

        // 1. Live Underlying Refraction & Frosted Lens Sample
        if (_underlay != null && _underlayBrush != null)
        {
            Rect targetBounds = new(0, 0, w, h);
            _underlayBrush.Viewbox = targetBounds;
            double zoom = 1.0 + 0.16 * _lensFactor;
            dc.PushTransform(new ScaleTransform(zoom, zoom, _curCenter.X, _curCenter.Y));
            dc.PushOpacity(0.24 * (1 - 0.30 * expandT));
            dc.DrawRectangle(_underlayBrush, null, targetBounds);
            dc.Pop();
            dc.Pop();
        }

        // 2. Dark smoked iOS 26 Liquid Glass tint & frost base
        var smokedFill = new LinearGradientBrush(
            Color.FromArgb((byte)(212 + 26 * expandT), 22, 24, 34),
            Color.FromArgb((byte)(222 + 22 * expandT), 12, 14, 20),
            new Point(0, 0), new Point(0, 1));
        dc.DrawGeometry(smokedFill, null, glassBody);

        // 3. Top-left specular highlight dome & bottom caustic sheen
        var domeSheen = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0.85, 1) };
        domeSheen.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(48 + 30 * (1 - expandT)), 255, 255, 255), 0));
        domeSheen.GradientStops.Add(new GradientStop(Color.FromArgb(6, 255, 255, 255), 0.38));
        domeSheen.GradientStops.Add(new GradientStop(Color.FromArgb(24, 220, 238, 255), 1));
        dc.DrawRectangle(domeSheen, null, mainRect);

        // 4. Interactive light spot following pointer / press glow
        if (_pointerPos != default && p > 0.25)
        {
            double spotAlpha = 0.08 + 0.10 * _pressGlow;
            var pointerGlow = new RadialGradientBrush(
                Color.FromArgb((byte)(255 * spotAlpha), 255, 255, 255),
                Colors.Transparent)
            {
                MappingMode = BrushMappingMode.Absolute,
                Center = _pointerPos,
                GradientOrigin = _pointerPos,
                RadiusX = 95,
                RadiusY = 95,
            };
            dc.DrawRectangle(pointerGlow, null, mainRect);
        }

        // 5. Melting 3-dot glyph at initial phase -> dissolves into card corner
        double dotsAlpha = 1.0 - SmoothStep(0.20, 0.55, p);
        if (dotsAlpha > 0.01)
        {
            var dotPos = new Point(
                Lerp(_curCenter.X, _anchorPos.X, dotsAlpha),
                Lerp(_curCenter.Y, _anchorPos.Y, dotsAlpha));
            double dotR = 2.0 * (1.0 + (1.0 - dotsAlpha) * 0.45);
            double spacing = 6.0;
            Brush dotBrush = Shades.White(0.95 * dotsAlpha);
            dc.DrawEllipse(dotBrush, null, new Point(dotPos.X - spacing, dotPos.Y), dotR, dotR);
            dc.DrawEllipse(dotBrush, null, new Point(dotPos.X, dotPos.Y), dotR, dotR);
            dc.DrawEllipse(dotBrush, null, new Point(dotPos.X + spacing, dotPos.Y), dotR, dotR);
        }

        // 6. Shockwave-warped Language Menu Items
        double contentAlpha = SmoothStep(0.35, 0.90, p);
        if (contentAlpha > 0.01 && _options.Count > 0)
        {
            double baseScale = Math.Clamp(Math.Min(_curHalfW / CardHalfW, _curHalfH / CardHalfH), 0.2, 1.22);
            double scaleX = baseScale * _textJellyX.Value;
            double scaleY = baseScale * _textJellyY.Value;
            double skewAngle = Math.Clamp(_openProgress.Velocity * 0.035, -4.5, 4.5);

            dc.PushTransform(new TranslateTransform(_curCenter.X, _curCenter.Y));
            dc.PushTransform(new ScaleTransform(scaleX, scaleY));
            dc.PushTransform(new SkewTransform(skewAngle, 0));

            double topY = -CardHalfH + 14;
            double rowH = (CardHeight - 28) / _options.Count;
            double padX = 16;

            for (int i = 0; i < _options.Count; i++)
            {
                Option opt = _options[i];
                bool selected = opt.Key == _selectedKey;
                bool hovered = i == _hoveredRow && p > 0.72;
                double rowY = topY + i * rowH;
                double rowMidY = rowY + rowH * 0.5;

                if (hovered || selected)
                {
                    var rowPill = new Rect(-CardHalfW + 8, rowY + 1.5, CardWidth - 16, rowH - 3);
                    double fillAlpha = hovered ? 0.16 : 0.10;
                    dc.DrawRoundedRectangle(Shades.White(fillAlpha * contentAlpha), null, rowPill, 11, 11);
                }

                // Badge chip ("RU", "EN"...)
                Brush badgeBrush = selected
                    ? new SolidColorBrush(Color.FromArgb((byte)(255 * contentAlpha), 10, 132, 255))
                    : Shades.White(0.14 * contentAlpha);
                var badgeRect = new Rect(-CardHalfW + padX, rowMidY - 9.5, 26, 19);
                dc.DrawRoundedRectangle(badgeBrush, null, badgeRect, 6, 6);

                FormattedText badgeFt = Format(opt.Badge, 10, FontWeights.Bold,
                    Shades.White((selected ? 1.0 : 0.78) * contentAlpha));
                dc.DrawText(badgeFt, new Point(
                    badgeRect.Left + (badgeRect.Width - badgeFt.Width) / 2,
                    rowMidY - badgeFt.Height / 2));

                // Language name
                FormattedText labelFt = Format(opt.Label, 13,
                    selected ? FontWeights.SemiBold : FontWeights.Normal,
                    Shades.White((selected ? 0.98 : 0.85) * contentAlpha));
                dc.DrawText(labelFt, new Point(-CardHalfW + padX + 34, rowMidY - labelFt.Height / 2));

                // Checkmark on selected language
                if (selected)
                {
                    double chX = CardHalfW - padX - 4;
                    var pen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(255 * contentAlpha), 48, 209, 88)), 2.0)
                    {
                        StartLineCap = PenLineCap.Round,
                        EndLineCap = PenLineCap.Round,
                        LineJoin = PenLineJoin.Round,
                    };
                    var geo = new StreamGeometry();
                    using (StreamGeometryContext g = geo.Open())
                    {
                        g.BeginFigure(new Point(chX - 8, rowMidY + 0.5), false, false);
                        g.LineTo(new Point(chX - 4.5, rowMidY + 4), true, false);
                        g.LineTo(new Point(chX + 2.5, rowMidY - 3.5), true, false);
                    }
                    dc.DrawGeometry(null, pen, geo);
                }
            }

            dc.Pop();
            dc.Pop();
            dc.Pop();
        }

        dc.Pop();

        // Crisp refractive specular bevel rim around the morphing glass body
        var rimBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(148, 255, 255, 255), 0));
        rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(40, 255, 255, 255), 0.48));
        rimBrush.GradientStops.Add(new GradientStop(Color.FromArgb(88, 220, 238, 255), 1));
        dc.DrawGeometry(null, new Pen(rimBrush, 1.15), glassBody);
    }

    FormattedText Format(string text, double size, FontWeight weight, Brush fill) => new(
        text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface(new FontFamily("./Fonts/#SF Pro Text, SF Pro Text, Segoe UI"), FontStyles.Normal, weight, FontStretches.Normal),
        size, fill, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    static double Lerp(double a, double b, double t) => a + (b - a) * t;

    static double SmoothStep(double e0, double e1, double x)
    {
        double t = Math.Clamp((x - e0) / (e1 - e0), 0, 1);
        return t * t * (3 - 2 * t);
    }
}
