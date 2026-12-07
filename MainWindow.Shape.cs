using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace DynamicIsland;

public partial class MainWindow
{
    const double MinPillSize = 24;
    const double MinScale = 0.01;
    const double ShadowFadeHeight = 50;
    const double OffscreenMargin = 30;
    const double PressedScale = 0.93, PressedOpenScale = 0.975, HoverScale = 1.07;
    const double BubbleGap = 7;
    const double BubbleTuckFactor = 1.6;
    const double BubbleVisibleSplit = 0.01, BubbleClickableSplit = 0.75;
    const double RecordBubbleWidth = 78, TimerBubbleWidth = 78, StopwatchBubbleWidth = 78, ShelfBubbleWidth = 54;
    const double BubbleOverlap = 11;
    const double ShelfBubblePadding = 13, ShelfBubblePaddingWithTimer = 10;
    const double MinViewScale = 0.5, MaxViewScale = 1.15;
    const double MotionBlurSpeed = 650;
    const double MaxMotionBlur = 4, MinMotionBlur = 0.1;
    const double CacheScaleTolerance = 0.001;
    const double ShadowReach = 100;
    const double PullHandleBottomInset = 6.5;
    const double PullHandleAppearDistance = 10;
    const double PullHandleHiddenWidth = 12, PullHandleMinWidth = 14, PullHandleProgressWidth = 14;
    const double PullHandleReadyWidth = 35, PullHandleOpenWidth = 44, PullHandleOverWidth = 7;
    const double PullHandleHiddenHeight = 2.2, PullHandleMinHeight = 2.4, PullHandleProgressHeight = 0.3;
    const double PullHandleReadyHeight = 3.0, PullHandleOpenHeight = 2.0;
    const double PullHandleHiddenOffsetY = 3.0, PullHandleOverDip = 1.5, PullHandleMaxDriftX = 4;
    const double PullHandleVisibleEpsilon = 0.004;
    static readonly TimeSpan GlassTime = TimeSpan.FromMilliseconds(300);

    readonly Spring _width = new(34), _height = new(34), _radius = new(17);
    readonly Spring _notchBlend = new(Settings.Notch ? 1 : 0, 260, 24);
    readonly Spring _scale = new(1, 320, 20), _offsetY = new(0, 260, 26), _leanX = new(0);
    readonly Spring _leanExpandLeft = new(0), _leanExpandRight = new(0);
    readonly Spring _userScale = new(Settings.Scale / 100.0, 240, 26), _topGap = new(Settings.Gap, 240, 26);
    readonly Spring _bubbleSplit = new(0), _bubbleScale = new(1, 320, 20);
    readonly Spring _lyricSnapX = new(0, 200, 28), _lyricSnapY = new(0, 200, 28);
    readonly Spring _bubbleRecord = new(0, 260, 24), _bubbleTimer = new(0, 260, 24), _bubbleStopwatch = new(0, 260, 24), _bubbleShelf = new(0, 260, 24), _bubbleUpdate = new(0, 260, 24), _shelfBubbleWidth = new(ShelfBubbleWidth, 260, 24), _timerBubbleWidth = new(TimerBubbleWidth, 260, 24), _stopwatchBubbleWidth = new(StopwatchBubbleWidth, 260, 24), _recordBubbleWidth = new(RecordBubbleWidth, 260, 24);
    readonly Spring _pullHandleAlpha = new(0, 680, 52), _pullHandleWidth = new(PullHandleHiddenWidth, 500, 38), _pullHandleHeight = new(PullHandleHiddenHeight, 500, 38);
    readonly Spring _pullHandleOffsetY = new(PullHandleHiddenOffsetY, 500, 38), _pullHandleDriftX = new(0, 500, 38);
    readonly BlurEffect _motionBlur = new() { Radius = 0, RenderingBias = RenderingBias.Performance };
    readonly FrameLoop _shapeLoop;
    readonly Glass _glass;
    readonly Spring[] _springs;
    Rect _clipRect = Rect.Empty;
    double _clipRadius, _lastNotchBlend = Settings.Notch ? 1 : 0;
    bool _lastNotch = Settings.Notch;
    bool _morphing, _pullHandleActive, _pullHandleWasReady, _pullHandleOpened;

    void UpdateTargets()
    {
        PillShape shape = ShapeOf(_view);
        if (_view == View.Idle) IdleView.Width = HasIdleWeather ? 172 : 118;
        bool compact = shape.Height < CompactMaxHeight;
        double pull = RubberBand(_pull, MaxPull);
        bool dragging = _grab is Grab.Pull or Grab.Lean;
        bool leaning = _grab == Grab.Lean && IsMediaActive;

        double lean = 0, expandLeft = 0, expandRight = 0;
        if (leaning)
        {
            double rawLean = _leanDrag;
            if (Settings.IslandAlign == IslandAlign.Right && rawLean > 0) rawLean = 0;
            else if (Settings.IslandAlign == IslandAlign.Left && rawLean < 0) rawLean = 0;

            double absLean = Math.Abs(rawLean);
            double leanRubber = (absLean * MaxLean) / (absLean + MaxLean);
            lean = Math.Sign(rawLean) * leanRubber;

            double excess = Math.Max(Math.Abs(_leanDrag) - DragThreshold, 0);
            double pocket = excess > 0 ? 30 + Math.Clamp(excess * 0.8, 0, 24) : 0;
            if (_leanDrag > DragThreshold) expandRight = pocket;
            else if (_leanDrag < -DragThreshold) expandLeft = pocket;
        }

        _leanX.Target = lean;
        _leanExpandLeft.Target = expandLeft;
        _leanExpandRight.Target = expandRight;
        _width.Target = shape.Width + pull * PullWidening + expandLeft + expandRight;
        _height.Target = shape.Height + pull;
        _radius.Target = shape.Radius + pull * PullRounding;

        if (MediaSpots.TryGetValue(_view, out MediaSpot spot))
        {
            _coverTop.Target = spot.CoverTop + pull / 2;
            _barsCenterY.Target = spot.BarsCenterY + pull / 2;
            AimCoverAtWholePixels(spot, shape.Width);
        }
        if (dragging) TuneDragSprings(true);
        UpdateBubbleTargets(compact);
        UpdatePullHandleTargets();
        _topGap.Target = Settings.Notch ? 0 : Settings.Gap;
        _notchBlend.Target = Settings.Notch ? 1 : 0;
        _offsetY.Target = (_hiddenByFullscreen || _sentAway) && !_ringing ? -(shape.Height + OffscreenMargin + Settings.Gap * 100.0 / Settings.Scale) : 0;
        _scale.Target = dragging ? 1 : _pressed ? (compact ? PressedScale : PressedOpenScale) : 1;
        _bubbleScale.Target = _bubblePressed ? PressedScale : 1;
        StartShapeLoop();
    }

    void UpdatePullHandleTargets()
    {
        bool pulling = _grab == Grab.Pull && _pull > DragThreshold;
        bool ready = pulling && _pull >= PullToOpen;

        if (pulling)
        {
            if (!_pullHandleActive)
            {
                _pullHandleOpened = false;
                if (_pullHandleAlpha.Value < BarelyVisible)
                {
                    _pullHandleWidth.Snap(PullHandleHiddenWidth);
                    _pullHandleHeight.Snap(PullHandleHiddenHeight);
                    _pullHandleOffsetY.Snap(PullHandleHiddenOffsetY);
                    _pullHandleDriftX.Snap(0);
                }
                _pullHandleAlpha.Tune(680, 52);
                _pullHandleWidth.Tune(500, 38);
                _pullHandleHeight.Tune(500, 38);
                _pullHandleOffsetY.Tune(500, 38);
                _pullHandleDriftX.Tune(500, 38);
            }

            if (ready != _pullHandleWasReady)
            {
                if (ready)
                {
                    _pullHandleWidth.Tune(440, 27);
                    _pullHandleHeight.Tune(440, 30);
                    _pullHandleOffsetY.Tune(440, 28);
                    _pullHandleAlpha.Tune(680, 52);
                    _pullHandleWidth.Velocity += 55;
                    _pullHandleOffsetY.Velocity += 18;
                }
                else
                {
                    _pullHandleWidth.Tune(420, 35);
                    _pullHandleHeight.Tune(420, 35);
                    _pullHandleOffsetY.Tune(420, 35);
                    _pullHandleAlpha.Tune(560, 47);
                }
            }

            double raw = _pull - DragThreshold;
            double progress = Math.Clamp(raw / (PullToOpen - DragThreshold), 0, 1);
            double appear = Math.Clamp(raw / PullHandleAppearDistance, 0, 1);
            double eased = 1 - (1 - progress) * (1 - progress);

            if (ready)
            {
                double over = Math.Max(_pull - PullToOpen, 0);
                _pullHandleAlpha.Target = 0.78;
                _pullHandleWidth.Target = PullHandleReadyWidth + RubberBand(over, PullHandleOverWidth);
                _pullHandleHeight.Target = PullHandleReadyHeight;
                _pullHandleOffsetY.Target = RubberBand(over, PullHandleOverDip);
            }
            else
            {
                _pullHandleAlpha.Target = appear * (0.14 + 0.24 * progress);
                _pullHandleWidth.Target = PullHandleMinWidth + PullHandleProgressWidth * eased;
                _pullHandleHeight.Target = PullHandleMinHeight + PullHandleProgressHeight * progress;
                _pullHandleOffsetY.Target = PullHandleHiddenOffsetY * (1 - appear);
            }
            _pullHandleDriftX.Target = Math.Sign(_pullDriftX) * RubberBand(Math.Abs(_pullDriftX), PullHandleMaxDriftX);
        }
        else if (_pullHandleActive || _pullHandleOpened)
        {
            if (_pullHandleOpened)
            {
                _pullHandleAlpha.Tune(980, 62);
                _pullHandleWidth.Tune(440, 36);
                _pullHandleHeight.Tune(480, 38);
                _pullHandleOffsetY.Tune(440, 36);
                _pullHandleDriftX.Tune(420, 34);
                _pullHandleWidth.Target = PullHandleOpenWidth;
                _pullHandleHeight.Target = PullHandleOpenHeight;
                _pullHandleOffsetY.Target = PullHandleHiddenOffsetY;
            }
            else
            {
                _pullHandleAlpha.Tune(460, 42);
                _pullHandleWidth.Tune(385, 35);
                _pullHandleHeight.Tune(385, 35);
                _pullHandleOffsetY.Tune(385, 35);
                _pullHandleDriftX.Tune(360, 32);
                _pullHandleWidth.Target = PullHandleHiddenWidth;
                _pullHandleHeight.Target = PullHandleHiddenHeight;
                _pullHandleOffsetY.Target = PullHandleHiddenOffsetY;
            }
            _pullHandleAlpha.Target = 0;
            _pullHandleDriftX.Target = 0;
        }

        _pullHandleActive = pulling;
        _pullHandleWasReady = ready;
    }

    void UpdateBubbleTargets(bool compact)
    {
        bool record = _obs.Recording && _view != View.Record;
        bool timer = _countdown.IsActive && _view != View.Timer;
        bool stopwatch = IsStopwatchActive && _view != View.Stopwatch;
        bool shelf = _shelf.Items.Count > 0;
        bool update = _updateBadgeAvailable && _view != View.Update;
        bool split = compact && (record || timer || stopwatch || shelf || update);
        _bubbleSplit.Target = split ? 1 : 0;
        if (compact) _bubbleSplit.Tune(140, 17);
        else _bubbleSplit.Tune(300, 30);
        if (!split) return;

        _bubbleRecord.Target = record ? 1 : 0;
        _bubbleTimer.Target = timer ? 1 : 0;
        _bubbleStopwatch.Target = stopwatch ? 1 : 0;
        _bubbleShelf.Target = shelf ? 1 : 0;
        _bubbleUpdate.Target = update ? 1 : 0;
        if (timer) _timerBubbleWidth.Target = _countdown.Remaining.TotalHours >= 1 ? 88 : TimerBubbleWidth;
        if (stopwatch) _stopwatchBubbleWidth.Target = _stopwatch.Elapsed.TotalHours >= 1 ? 88 : StopwatchBubbleWidth;
        if (shelf) _shelfBubbleWidth.Target = MeasureShelfBubble();
        if (_bubbleSplit.Value >= BarelyVisible) return;

        _bubbleRecord.Snap(_bubbleRecord.Target);
        _bubbleTimer.Snap(_bubbleTimer.Target);
        _bubbleStopwatch.Snap(_bubbleStopwatch.Target);
        _bubbleShelf.Snap(_bubbleShelf.Target);
        _bubbleUpdate.Snap(_bubbleUpdate.Target);
        _timerBubbleWidth.Snap(_timerBubbleWidth.Target);
        _stopwatchBubbleWidth.Snap(_stopwatchBubbleWidth.Target);
        _shelfBubbleWidth.Snap(_shelfBubbleWidth.Target);
    }

    static double RubberBand(double distance, double limit) => limit * (1 - 1 / (distance * DragFollow / limit + 1));

    void TuneDragSprings(bool tight)
    {
        (double stiffness, double damping) = tight ? (900.0, 60.0) : (300.0, 21.0);
        _width.Tune(stiffness, damping);
        _height.Tune(stiffness, damping);
        _leanExpandLeft.Tune(stiffness, damping);
        _leanExpandRight.Tune(stiffness, damping);
        foreach (Spring spring in _spotSprings) spring.Tune(stiffness, damping);
        _radius.Tune(tight ? 900 : 300, tight ? 60 : 30);
        _leanX.Tune(tight ? 900 : 230, tight ? 60 : 15);
    }

    double MeasureShelfBubble()
    {
        BubbleShelf.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return Math.Max(ShelfBubbleWidth, BubbleShelf.DesiredSize.Width - BubbleShelf.Margin.Right + 2 * ShelfBubblePadding);
    }

    void StartShapeLoop() => _shapeLoop.Start();

    bool AdvanceShape(double dt)
    {
        bool moving = false;
        foreach (Spring spring in _springs) moving |= spring.Advance(dt);
        bool rimMoving = Body.Advance(dt);
        if (_userScale.Moving && Settings.IslandAlign != IslandAlign.Center)
        {
            RepositionWindow();
        }
        if (moving || IsLyricSettling || _clipRect.IsEmpty)
        {
            ApplyShape();
            if (!moving) EndMorph();
        }
        return moving || IsLyricSettling || rimMoving;
    }

    void ApplyShape()
    {
        double w = Math.Max(_width.Value, MinPillSize), h = Math.Max(_height.Value, MinPillSize);
        double maxR = Math.Min(w, h) / 2.0;
        double effectiveRadius = Math.Clamp(Settings.Radius, 0, maxR);
        double pillLeft = (HostWidth - w) / 2;
        var pill = new Rect(pillLeft, 0, w, h);
        double scale = Math.Max(_scale.Value, MinScale), size = Math.Max(_userScale.Value, MinScale);
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleY;

        double alignOffsetX = Settings.IslandAlign switch
        {
            IslandAlign.Left => (w - HostWidth) / 2.0,
            IslandAlign.Right => (HostWidth - w) / 2.0,
            _ => 0
        };

        double notch = Math.Clamp(_notchBlend.Value, 0, 1);
        Pill.Width = w;
        Pill.Height = h;
        Pill.CornerRadius = new CornerRadius(effectiveRadius * (1 - notch), effectiveRadius * (1 - notch), effectiveRadius, effectiveRadius);
        Top = Settings.PosY * (1 - notch);
        Canvas.SetLeft(BackdropBox, pill.Left);
        BackdropBox.Width = w;
        BackdropBox.Height = h;
        Shadow.Opacity = Settings.Shadow ? (0.34 + 0.66 * Math.Clamp((h - CompactMaxHeight) / ShadowFadeHeight, 0, 1)) : 0;

        FitMediaViews(w, h);
        if (_morphing) FitViews(w, h);
        else if (_view is View.Idle or View.Timer or View.Stopwatch or View.Record)
        {
            double extra = Settings.Notch ? BubbleExtraWidth() : 0;
            if (_view == View.Timer) TimerView.Width = Math.Max(w - extra, 132);
            else if (_view == View.Stopwatch) StopwatchView.Width = Math.Max(w - extra, 132);
            OffsetOf(_views[_view]).X = extra > 0 ? (Settings.IslandAlign == IslandAlign.Right ? extra / 2 : -extra / 2) : 0;
        }
        ApplyMotionBlur();
        ApplyShelfScroll();
        ApplyLookScroll();
        ApplySettingsScroll();
        ApplyUpdateNotesScroll();
        StretchVolumeBar();

        IslandScale.ScaleX = IslandScale.ScaleY = scale;
        RootSize.ScaleX = RootSize.ScaleY = size;
        RootMove.X = alignOffsetX;
        RootMove.Y = _offsetY.Value + _topGap.Value / size;
        double leanShift = _leanX.Value + (Settings.IslandAlign == IslandAlign.Center ? (_leanExpandRight.Value - _leanExpandLeft.Value) * 0.5 : 0);
        RootLean.X = Math.Round(leanShift * size * dpi) / (size * dpi);
        SharpenLyricCache(dpi);

        PlaceCoverAndBars(pill);
        PlaceBubble(pill, effectiveRadius, scale);
        PlaceGestureHints(pill);

        Geometry? outer = Body.OuterGeometry;
        if (pill != _clipRect || effectiveRadius != _clipRadius || Settings.Notch != _lastNotch || Math.Abs(notch - _lastNotchBlend) > 0.002 || !ReferenceEquals(Shadow.Data, outer))
        {
            _clipRect = pill;
            _clipRadius = effectiveRadius;
            _lastNotch = Settings.Notch;
            _lastNotchBlend = notch;
            Geometry pillOutline = Squircle.Blend(pill, effectiveRadius, notch);
            (Rect inside, double insideRadius) = Body.PillInside;
            double effectiveInsideRadius = Math.Clamp(effectiveRadius - 1.5, 0, insideRadius);
            Geometry insideClip = inside.IsEmpty ? pillOutline : Squircle.Blend(inside, effectiveInsideRadius, notch);
            Host.Clip = Shared.Clip = insideClip;
            Backdrops.Clip = GestureHints.Clip = insideClip;
            Shadow.Data = outer ?? pillOutline;
            Shadow.Clip = _glass.IsOn && Shadow.Data != null ? Around(Shadow.Data) : null;
        }
        CutGlass(dpi);
    }

    void PlaceGestureHints(Rect pill)
    {
        bool leaning = _grab == Grab.Lean && IsMediaActive;
        double extra = (_view == View.Media && Settings.Notch) ? BubbleExtraWidth() : 0;
        bool splitLeft = Settings.IslandAlign == IslandAlign.Right;
        double extraLeft = splitLeft ? extra : 0, extraRight = splitLeft ? 0 : extra;
        bool invert = Settings.InvertMediaGesture;

        // Hint for drag RIGHT: sits inside the dedicated _leanExpandRight pocket on the right side
        double rightPocket = _view == View.Media ? _leanExpandRight.Value : 0;
        double rightProgress = Math.Clamp(rightPocket / 30.0, 0, 1);
        bool rightReady = leaning && _leanDrag >= LeanToSkip;
        LeanRightHint.Opacity = rightPocket > 5 ? rightProgress : 0;
        LeanRightScale.ScaleX = LeanRightScale.ScaleY = rightReady ? 1.12 : 0.72 + 0.30 * rightProgress;
        LeanRightMove.X = pill.Right - extraRight - LeanRightHint.Width - 6;
        LeanRightMove.Y = (pill.Height - LeanRightHint.Height) / 2;
        LeanRightIcon.Kind = invert ? Glyph.Chevron : Glyph.Back;
        LeanRightIcon.Fill = rightReady ? _accentBrush : Brushes.White;

        // Hint for drag LEFT: sits inside the dedicated _leanExpandLeft pocket on the left side
        double leftPocket = _view == View.Media ? _leanExpandLeft.Value : 0;
        double leftProgress = Math.Clamp(leftPocket / 30.0, 0, 1);
        bool leftReady = leaning && -_leanDrag >= LeanToSkip;
        LeanLeftHint.Opacity = leftPocket > 5 ? leftProgress : 0;
        LeanLeftScale.ScaleX = LeanLeftScale.ScaleY = leftReady ? 1.12 : 0.72 + 0.30 * leftProgress;
        LeanLeftMove.X = pill.Left + extraLeft + 6;
        LeanLeftMove.Y = (pill.Height - LeanLeftHint.Height) / 2;
        LeanLeftIcon.Kind = invert ? Glyph.Back : Glyph.Chevron;
        LeanLeftIcon.Fill = leftReady ? _accentBrush : Brushes.White;

        double handleAlpha = Math.Clamp(_pullHandleAlpha.Value, 0, 1);
        bool showHandle = pill.Height < CompactMaxHeight && _grab == Grab.Pull && handleAlpha > PullHandleVisibleEpsilon;
        PullHandle.SetVisible(showHandle);
        if (showHandle)
        {
            double handleW = Math.Clamp(_pullHandleWidth.Value, 2, Math.Max(pill.Width - 16, 2));
            double handleH = Math.Clamp(_pullHandleHeight.Value, 1, 6);
            double centerX = pill.Left + pill.Width / 2 + _pullHandleDriftX.Value;
            double centerY = pill.Bottom - PullHandleBottomInset + _pullHandleOffsetY.Value;

            PullHandle.Opacity = handleAlpha;
            PullHandle.Width = handleW;
            PullHandle.Height = handleH;
            PullHandle.CornerRadius = new CornerRadius(handleH / 2);
            PullHandleMove.X = centerX - handleW / 2;
            PullHandleMove.Y = centerY - handleH / 2;
        }
        else if (_pullHandleAlpha.Target <= 0)
        {
            _pullHandleOpened = false;
        }
    }

    void SharpenLyricCache(double dpi)
    {
        double sharp = Math.Max(_userScale.Target, MinScale) * dpi;
        if (Math.Abs(_lyricCache.RenderAtScale - sharp) > CacheScaleTolerance) _lyricCache.RenderAtScale = sharp;
        AimLyricAtWholePixels(dpi);
    }

    bool IsLyricSettling => _lyricSnapX.Value != _lyricSnapX.Target || _lyricSnapY.Value != _lyricSnapY.Target;

    void AimLyricAtWholePixels(double dpi)
    {
        if (_view == View.Media && LyricBox.IsVisible && Root.TransformToAncestor(this) is Transform place)
        {
            Point inIsland = LyricBox.TranslatePoint(new Point(-LyricSnap.X, -LyricSnap.Y), Island);
            Matrix toWindow = place.Value;
            Point unscaled = toWindow.Transform(inIsland + VisualTreeHelper.GetOffset(Island));
            double pixelsPerUnit = Math.Max(toWindow.M11, MinScale) * dpi;
            _lyricSnapX.Target = (Math.Round(unscaled.X * dpi) - unscaled.X * dpi) / pixelsPerUnit;
            _lyricSnapY.Target = (Math.Round(unscaled.Y * dpi) - unscaled.Y * dpi) / pixelsPerUnit;
        }
        LyricSnap.X = _lyricSnapX.Value;
        LyricSnap.Y = _lyricSnapY.Value;
    }

    static Geometry Around(Geometry hole)
    {
        var around = new GeometryGroup { FillRule = FillRule.EvenOdd };
        around.Children.Add(new RectangleGeometry(new Rect(-ShadowReach, -ShadowReach, HostWidth + 2 * ShadowReach, HostHeight + 2 * ShadowReach)));
        around.Children.Add(hole);
        return around;
    }

    void CutGlass(double dpi)
    {
        if (!_glass.IsOn || Body.TransformToAncestor(this) is not Transform place) return;
        Matrix toPixels = place.Value;
        toPixels.Scale(dpi, dpi);
        _glass.Cut(Body.InnerGeometry, Body.BevelRingGeometry, Body.PillInside, Body.BubbleInside, toPixels);
    }

    void SyncGlass(bool animate)
    {
        if (Settings.Glass)
        {
            _glass.SyncMode();
            _glass.Show();
            Reshape();
        }
        Body.Thin(Settings.Glass, animate ? GlassTime : TimeSpan.Zero, HideGlassOnceCovered);
    }

    void HideGlassOnceCovered()
    {
        if (Settings.Glass || !_glass.IsOn) return;
        _glass.Hide();
        Reshape();
    }

    void Reshape()
    {
        _clipRect = Rect.Empty;
        ApplyShape();
    }

    void ApplyMotionBlur()
    {
        if (Host.Effect != null) Host.Effect = null;
    }

    void PlaceBubble(Rect pill, double r, double scale)
    {
        double split = _bubbleSplit.Value, bubble = Math.Max(_bubbleScale.Value, MinScale);
        double record = Math.Clamp(_bubbleRecord.Value, 0, 1);
        double timer = Math.Clamp(_bubbleTimer.Value, 0, 1);
        double stopwatch = Math.Clamp(_bubbleStopwatch.Value, 0, 1);
        double update = Math.Clamp(_bubbleUpdate.Value, 0, 1);
        double shelf = Math.Clamp(_bubbleShelf.Value, 0, 1);

        double recordWidth = _recordBubbleWidth.Value;
        double timerWidth = _timerBubbleWidth.Value;
        double stopwatchWidth = _stopwatchBubbleWidth.Value;
        double updateWidth = 56;
        double shelfWidth = _shelfBubbleWidth.Value;

        double seams = Math.Max(record + timer + stopwatch + update + shelf - 1, 0);
        double wide = Math.Max(
            recordWidth * record + timerWidth * timer + stopwatchWidth * stopwatch + updateWidth * update + shelfWidth * shelf - BubbleOverlap * seams,
            Bubble.Height);
        bool hasBubble = (_obs.Recording && _view != View.Record)
            || (_countdown.IsActive && _view != View.Timer)
            || (IsStopwatchActive && _view != View.Stopwatch)
            || (_shelf.Items.Count > 0)
            || (_updateBadgeAvailable && _view != View.Update);
        bool apart = split > BubbleVisibleSplit;
        bool showBubble = hasBubble && apart;
        Bubble.SetVisible(showBubble);
        Bubble.Width = wide;
        BubbleBody.Opacity = Math.Clamp(split * 4 - 3, 0, 1);
        Bubble.IsHitTestVisible = split > BubbleClickableSplit;

        double x = 0;
        BubbleRecord.SetVisible(record > 0.02);
        BubbleRecord.Width = Math.Max(recordWidth - 2, 0);
        BubbleRecord.Opacity = Math.Clamp(record * 2 - 1, 0, 1);
        BubbleRecord.Margin = new Thickness(x, 0, 0, 0);
        x += (recordWidth - BubbleOverlap) * record;

        BubbleTimer.SetVisible(timer > 0.02);
        BubbleTimer.Width = Math.Max(timerWidth - 2, 0);
        BubbleTimer.Opacity = Math.Clamp(timer * 2 - 1, 0, 1);
        BubbleTimer.Margin = new Thickness(x, 0, 0, 0);
        x += (timerWidth - BubbleOverlap) * timer;

        BubbleStopwatch.SetVisible(stopwatch > 0.02);
        BubbleStopwatch.Width = Math.Max(stopwatchWidth - 2, 0);
        BubbleStopwatch.Opacity = Math.Clamp(stopwatch * 2 - 1, 0, 1);
        BubbleStopwatch.Margin = new Thickness(x, 0, 0, 0);
        x += (stopwatchWidth - BubbleOverlap) * stopwatch;

        BubbleUpdate.SetVisible(update > 0.02);
        BubbleUpdate.Width = updateWidth;
        BubbleUpdate.Opacity = Math.Clamp(update * 2 - 1, 0, 1);
        BubbleUpdate.Margin = new Thickness(x, 0, 0, 0);

        bool hasLeftOfShelf = record > 0 || timer > 0 || stopwatch > 0 || update > 0;
        BubbleShelf.SetVisible(shelf > 0.02);
        BubbleShelf.Opacity = Math.Clamp(shelf * 2 - 1, 0, 1);
        BubbleShelf.Margin = new Thickness(0, 0, hasLeftOfShelf ? ShelfBubblePaddingWithTimer : ShelfBubblePadding, 0);

        bool splitLeft = Settings.IslandAlign == IslandAlign.Right;

        double notch = Math.Clamp(_notchBlend.Value, 0, 1);
        if (Settings.Notch)
        {
            BubbleMove.X = splitLeft
                ? -(pill.Width - wide) / 2 + 8
                : (pill.Width - wide) / 2 - 8;
            BubbleMove.Y = (pill.Height - Bubble.Height) / 2;

            // One solid island in Notch mode
            Body.SetShape(pill, r, Rect.Empty, notch);
            BubbleScale.ScaleX = BubbleScale.ScaleY = 1.0;
        }
        else
        {
            double tuck = Math.Max(r - Bubble.Height / 2, 0) * BubbleTuckFactor * (1 - Math.Clamp(split, 0, 1));
            double moveX = splitLeft
                ? -(pill.Width - wide) / 2 - (BubbleGap + wide) * split + tuck
                : (pill.Width - wide) / 2 + (BubbleGap + wide) * split - tuck;
            BubbleMove.X = moveX;
            BubbleMove.Y = (pill.Height - Bubble.Height * bubble) / 2;

            double bubbleLeft = (HostWidth - wide) / 2 + moveX;
            double bubbleTop = (pill.Height - Bubble.Height * bubble) / 2;
            var bubbleRect = new Rect(bubbleLeft, bubbleTop, wide * bubble, Bubble.Height * bubble);
            Body.SetShape(pill, r, apart && hasBubble ? bubbleRect : Rect.Empty, notch);
            BubbleScale.ScaleX = BubbleScale.ScaleY = bubble;
        }

        BubbleBody.Opacity = Math.Clamp(split * 4 - 3, 0, 1);
        Bubble.IsHitTestVisible = split > BubbleClickableSplit;
    }

    void FitViews(double w, double h)
    {
        foreach (FrameworkElement view in _views.Values)
        {
            if (view.Visibility != Visibility.Visible) continue;
            FitView(view, Math.Clamp(Math.Min(w / view.Width, h / view.Height), MinViewScale, MaxViewScale), (h - view.Height) / 2);
        }
    }

    static void FitView(FrameworkElement view, double scale, double offsetY)
    {
        ScaleTransform fit = FitScaleOf(view);
        fit.ScaleX = fit.ScaleY = scale;
        OffsetOf(view).Y = offsetY;
    }

    void EndMorph()
    {
        if (!_morphing || _grab == Grab.Pull) return;
        _morphing = false;
        foreach (FrameworkElement view in _views.Values) FitView(view, 1, 0);
        Host.Effect = null;
    }
}
