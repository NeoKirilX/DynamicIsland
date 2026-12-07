using System.Globalization;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using static DynamicIsland.Motion;

namespace DynamicIsland;

public sealed class CompactLyric : FrameworkElement
{
    const double FontSize = 12;
    const string Ellipsis = "…";
    const char FirstJoinedLetter = '֐', LastJoinedLetter = 'ࣿ';

    const double LineBlur = 6;
    const double LetterBlur = 4;
    const double BaseEnterMs = 380, BaseLeaveMs = 260, EnterWaitMs = 90;
    const int MaxClusters = 2;

    enum AnimMode { Slide, Wave, Letters, Bounce, Zoom, Cascade }

    sealed class Piece(Brush fill, ScaleTransform size, TranslateTransform shift, RotateTransform rotate, int index)
    {
        public int Index => index;

        public void Animate(double fromOpacity, double toOpacity, double fromX, double toX, double fromY, double toY,
            double fromScale, double toScale, double fromRotDeg, double toRotDeg,
            TimeSpan wait, TimeSpan run, IEasingFunction travel, IEasingFunction fade)
        {
            fill.BeginAnimation(Brush.OpacityProperty, Delayed(fromOpacity, toOpacity, wait, run, fade));
            shift.BeginAnimation(TranslateTransform.XProperty, Delayed(fromX, toX, wait, run, travel));
            shift.BeginAnimation(TranslateTransform.YProperty, Delayed(fromY, toY, wait, run, travel));
            size.BeginAnimation(ScaleTransform.ScaleXProperty, Delayed(fromScale, toScale, wait, run, travel));
            size.BeginAnimation(ScaleTransform.ScaleYProperty, Delayed(fromScale, toScale, wait, run, travel));
            rotate.BeginAnimation(RotateTransform.AngleProperty, Delayed(fromRotDeg, toRotDeg, wait, run, travel));
        }
    }

    sealed class Cluster(ContainerVisual visual, Piece[] pieces)
    {
        BlurEffect? _blur;

        public Piece[] Pieces => pieces;

        public void Haze(double from, double to, TimeSpan wait, TimeSpan run, IEasingFunction fade)
        {
            BlurEffect blur = _blur = new BlurEffect { Radius = from };
            visual.Effect = null;
            var change = new DoubleAnimation(from, to, run) { BeginTime = wait, EasingFunction = fade };
            change.CurrentStateInvalidated += (clock, _) =>
            {
                if (ReferenceEquals(_blur, blur) && ((Clock)clock!).CurrentState == ClockState.Active) visual.Effect = blur;
            };
            change.Completed += (_, _) =>
            {
                if (ReferenceEquals(visual.Effect, blur)) visual.Effect = null;
            };
            blur.BeginAnimation(BlurEffect.RadiusProperty, change);
        }
    }

    static readonly IEasingFunction Sink = new CubicEase { EasingMode = EasingMode.EaseIn };
    static readonly IEasingFunction Settle = new CubicEase { EasingMode = EasingMode.EaseOut };
    static readonly IEasingFunction Launch = new QuadraticEase { EasingMode = EasingMode.EaseIn };
    static readonly IEasingFunction Land = new QuinticEase { EasingMode = EasingMode.EaseOut };
    static readonly IEasingFunction SpringPop = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };

    readonly VisualCollection _visuals;
    Cluster[] _clusters = [];
    readonly List<TranslateTransform> _partShifts = [];
    readonly List<Point> _partMiddles = [];
    readonly LinearGradientBrush _karaokeMask = CreateKaraokeMask();
    readonly FrameLoop _karaokeLoop;
    Parting? _parting;
    int _pieceCount;
    Size _size;
    AnimMode _mode;
    bool _isWordless;
    bool _karaokeActive;
    double _karaokeTarget, _karaokeShown;

    static LinearGradientBrush CreateKaraokeMask()
    {
        var b = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(0, 0), EndPoint = new Point(100, 0) };
        b.GradientStops.Add(new GradientStop(Colors.Black, 0));
        b.GradientStops.Add(new GradientStop(Colors.Black, 0));
        b.GradientStops.Add(new GradientStop(Colors.Black.WithAlpha(0.55), 0));
        b.GradientStops.Add(new GradientStop(Colors.Black.WithAlpha(0.55), 1));
        return b;
    }

    internal void SetProgress(double progress, bool active)
    {
        if (!active || _isWordless || _size.Width <= 1)
        {
            _karaokeActive = false;
            _karaokeLoop.Stop();
            if (OpacityMask != null) OpacityMask = null;
            return;
        }
        double clamped = Math.Clamp(progress, 0, 1);
        if (!_karaokeActive)
        {
            _karaokeActive = true;
            _karaokeShown = clamped;
        }
        _karaokeTarget = clamped;
        ApplyKaraokeMask(_karaokeShown);
        if (Math.Abs(_karaokeTarget - _karaokeShown) > 0.002) _karaokeLoop.Start();
    }

    bool TickKaraoke(double dt)
    {
        if (!_karaokeActive || _isWordless || _size.Width <= 1) return false;
        double diff = _karaokeTarget - _karaokeShown;
        if (Math.Abs(diff) <= 0.001)
        {
            _karaokeShown = _karaokeTarget;
            ApplyKaraokeMask(_karaokeShown);
            return false;
        }
        _karaokeShown += diff * Math.Min(1.0, dt * 16.0);
        ApplyKaraokeMask(_karaokeShown);
        return true;
    }

    void ApplyKaraokeMask(double progress)
    {
        double w = _size.Width;
        const double edge = 18.0;
        double at = Math.Clamp(progress, 0, 1) * (w + edge) - edge;
        _karaokeMask.EndPoint = new Point(w, 0);
        _karaokeMask.GradientStops[1].Offset = Math.Clamp(at / w, 0, 1);
        _karaokeMask.GradientStops[2].Offset = Math.Clamp((at + edge) / w, 0, 1);
        if (!ReferenceEquals(OpacityMask, _karaokeMask)) OpacityMask = _karaokeMask;
    }

    public CompactLyric()
    {
        _visuals = new VisualCollection(this);
        _karaokeLoop = new FrameLoop(TickKaraoke);
        RenderTransform = new TransformGroup { Children = { Offset, Centring } };
    }

    public string Text { get; private set; } = "";

    public TranslateTransform Offset { get; } = new();

    public TranslateTransform Centring { get; } = new();

    public double IslandWidth { get; set; }

    protected override int VisualChildrenCount => _visuals.Count;

    protected override Visual GetVisualChild(int index) => _visuals[index];

    protected override Size MeasureOverride(Size available) => _size;

    internal void Show(string text, Brush brush, double maxWidth, LyricChange change, bool preview = false)
    {
        Text = text;
        _karaokeActive = false;
        _karaokeShown = _karaokeTarget = 0;
        _karaokeLoop.Stop();
        OpacityMask = null;
        Offset.BeginAnimation(TranslateTransform.YProperty, null);
        Offset.Y = 0;

        _isWordless = Lyric.IsWordless(text);
        if (_isWordless)
        {
            FormattedText sample = Format("...", brush);
            _size = new Size(34, Math.Max(sample.Height, 16));
            _mode = AnimMode.Bounce;
            _visuals.Clear();
            _partShifts.Clear();
            _partMiddles.Clear();
            _pieceCount = 3;
            var visual = new ContainerVisual();
            _visuals.Add(visual);
            var pieces = new Piece[3];
            double cy = _size.Height / 2;
            for (int i = 0; i < 3; i++)
            {
                double cx = 7 + i * 10;
                Brush fill = brush.Clone();
                var size = new ScaleTransform(1, 1, cx, cy);
                var rotate = new RotateTransform(0, cx, cy);
                var shift = new TranslateTransform();
                var part = new TranslateTransform();
                _partShifts.Add(part);
                _partMiddles.Add(new Point(cx, cy));
                var dotVis = new DrawingVisual { Transform = new TransformGroup { Children = { size, rotate, shift, part } } };
                using (DrawingContext dc = dotVis.RenderOpen())
                    dc.DrawEllipse(fill, null, new Point(cx, cy), 2.7, 2.7);
                visual.Children.Add(dotVis);
                pieces[i] = new Piece(fill, size, shift, rotate, i);
            }
            _clusters = [new Cluster(visual, pieces)];
            _parting = null;
            InvalidateMeasure();
            return;
        }

        string shown = Fit(text, maxWidth);
        FormattedText whole = Format(shown, brush);
        _size = new Size(whole.WidthIncludingTrailingWhitespace, whole.Height);

        bool joined = shown.Any(letter => letter is >= FirstJoinedLetter and <= LastJoinedLetter);
        _mode = joined ? AnimMode.Slide : change switch
        {
            LyricChange.Smooth => AnimMode.Slide,
            LyricChange.Wave => AnimMode.Wave,
            LyricChange.Drum => AnimMode.Letters,
            LyricChange.Bounce => AnimMode.Bounce,
            LyricChange.Zoom => AnimMode.Zoom,
            LyricChange.Cascade => AnimMode.Cascade,
            _ => AnimMode.Wave,
        };

        _visuals.Clear();
        _partShifts.Clear();
        _partMiddles.Clear();
        (int Start, int Length)[] parts = [.. Split(shown, _mode)];
        _pieceCount = parts.Length;
        int clusterSize = Math.Max((parts.Length + MaxClusters - 1) / MaxClusters, 1);
        _clusters = [.. parts.Chunk(clusterSize).Select(cluster => CreateCluster(whole, shown, cluster, brush))];
        _parting = _mode != AnimMode.Slide ? new Parting([.. _partMiddles]) : null;
        InvalidateMeasure();
    }

    internal bool Part(Point? pointer, double dt)
    {
        if (_parting == null) return false;
        bool moving = _parting.Advance(pointer, dt);
        for (int i = 0; i < _parting.Count; i++)
        {
            Vector offset = _parting[i];
            _partShifts[i].X = offset.X;
            _partShifts[i].Y = offset.Y;
        }
        return moving;
    }

    double SpeedFactor => Math.Clamp(Settings.LyricAnimSpeed / 100.0, 0.5, 2.0);
    double FlyHeight => Math.Clamp(Settings.LyricAnimHeight * 0.35, 6.0, 14.0);
    double StaggerFrac => Math.Clamp(Settings.LyricAnimStagger / 80.0, 0.12, 0.55);

    internal void Enter(bool fast = false)
    {
        BeginAnimation(OpacityProperty, null);
        Offset.BeginAnimation(TranslateTransform.YProperty, null);
        Effect = null;
        Opacity = 1;

        if (_isWordless)
        {
            foreach (Cluster cluster in _clusters)
            {
                foreach (Piece p in cluster.Pieces)
                {
                    p.Animate(0.35, 1.0, 0, 0, 1.5, -1.5, 0.85, 1.12, 0, 0,
                        TimeSpan.FromMilliseconds(p.Index * 140), TimeSpan.FromMilliseconds(480), Settle, Settle);
                }
            }
            return;
        }

        double totalMs = (fast ? 170 : BaseEnterMs) / SpeedFactor;
        double waitBaseMs = (fast ? 0 : EnterWaitMs) / SpeedFactor;
        double fly = fast ? Math.Min(FlyHeight, 6.0) : FlyHeight;

        if (_mode == AnimMode.Slide)
        {
            Offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(fly, 0, Ms(totalMs)) { EasingFunction = Settle });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(totalMs * 0.8)));
            return;
        }

        double runMs = totalMs * (1.0 - StaggerFrac);
        double staggerMs = totalMs * StaggerFrac;
        int n = Math.Max(_pieceCount - 1, 1);
        IEasingFunction travel = _mode is AnimMode.Bounce or AnimMode.Cascade ? SpringPop : Land;

        foreach (Cluster cluster in _clusters)
        {
            foreach (Piece p in cluster.Pieces)
            {
                double rel = (double)p.Index / n;
                double dFrac = _mode switch
                {
                    AnimMode.Letters => Math.Clamp(StaggerFrac * (1.0 - rel) + (((p.Index * 11 + 7) % 19) / 19.0 - 0.5) * 0.18, 0, StaggerFrac),
                    AnimMode.Bounce => StaggerFrac * (1.0 - Math.Abs(rel - 0.5) * 2.0),
                    _ => StaggerFrac * rel,
                };
                double delayMs = waitBaseMs + (dFrac / Math.Max(StaggerFrac, 0.01)) * staggerMs;

                double fromDx = _mode == AnimMode.Letters ? Math.Sin(p.Index * 1.5) * 4.0 : 0;
                double fromDy = _mode == AnimMode.Zoom ? 2.0 : fly;
                double fromScale = _mode == AnimMode.Zoom ? 0.45 : _mode == AnimMode.Bounce ? 0.78 : 1.0;
                double fromRot = _mode switch
                {
                    AnimMode.Letters => -Math.Sin(p.Index * 2.1) * 10.3,
                    AnimMode.Cascade => -18.0,
                    _ => 0,
                };
                p.Animate(0, 1, fromDx, 0, fromDy, 0, fromScale, 1.0, fromRot, 0,
                    TimeSpan.FromMilliseconds(delayMs), TimeSpan.FromMilliseconds(runMs), travel, Settle);
            }
        }
    }

    internal void Leave(bool snap)
    {
        _karaokeLoop.Stop();
        if (snap)
        {
            BeginAnimation(OpacityProperty, null);
            Opacity = 0;
            return;
        }

        double totalMs = BaseLeaveMs / SpeedFactor;
        double fly = FlyHeight;

        if (_mode == AnimMode.Slide)
        {
            Offset.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-fly, Ms(totalMs)) { EasingFunction = Sink });
            BeginAnimation(OpacityProperty, new DoubleAnimation(0, Ms(totalMs * 0.85)));
            return;
        }

        double runMs = totalMs * (1.0 - StaggerFrac);
        double staggerMs = totalMs * StaggerFrac;
        int n = Math.Max(_pieceCount - 1, 1);

        foreach (Cluster cluster in _clusters)
        {
            foreach (Piece p in cluster.Pieces)
            {
                double rel = (double)p.Index / n;
                double dFrac = _mode switch
                {
                    AnimMode.Letters => Math.Clamp(StaggerFrac * rel + (((p.Index * 7 + 13) % 17) / 17.0 - 0.5) * 0.20, 0, StaggerFrac),
                    AnimMode.Bounce => StaggerFrac * (1.0 - Math.Abs(rel - 0.5) * 2.0),
                    _ => StaggerFrac * rel,
                };
                double delayMs = (dFrac / Math.Max(StaggerFrac, 0.01)) * staggerMs;

                double toDx = _mode switch
                {
                    AnimMode.Letters => Math.Sin(p.Index * 1.8 + 0.5) * 5.0,
                    AnimMode.Bounce => Math.Sin(p.Index * 2.7) * 4.0,
                    _ => 0,
                };
                double toDy = _mode == AnimMode.Zoom ? -2.0 : -fly;
                double toScale = _mode == AnimMode.Zoom ? 1.35 : _mode == AnimMode.Bounce ? 0.78 : 1.0;
                double toRot = _mode switch
                {
                    AnimMode.Letters => Math.Sin(p.Index * 2.3 + 1.1) * 11.5,
                    AnimMode.Bounce => Math.Sin(p.Index * 3.1) * 8.6,
                    AnimMode.Cascade => 18.0,
                    _ => 0,
                };
                p.Animate(1, 0, 0, toDx, 0, toDy, 1.0, toScale, 0, toRot,
                    TimeSpan.FromMilliseconds(delayMs), TimeSpan.FromMilliseconds(runMs), Launch, Launch);
            }
        }
    }

    static IEnumerable<(int Start, int Length)> Split(string text, AnimMode mode)
    {
        if (mode == AnimMode.Slide && !IosEmoji.ContainsEmoji(text))
            return text.Length > 0 ? [(0, text.Length)] : [];

        int[] starts = StringInfo.ParseCombiningCharacters(text);
        return starts
            .Select((start, i) => (start, (i + 1 < starts.Length ? starts[i + 1] : text.Length) - start))
            .Where(letter => !char.IsWhiteSpace(text[letter.start]));
    }

    Cluster CreateCluster(FormattedText whole, string text, (int Start, int Length)[] parts, Brush brush)
    {
        var visual = new ContainerVisual();
        _visuals.Add(visual);
        int baseIdx = _partMiddles.Count;
        return new Cluster(visual, [.. parts.Select((part, i) => CreatePiece(visual, whole, text, part.Start, part.Length, brush, baseIdx + i))]);
    }

    Piece CreatePiece(ContainerVisual cluster, FormattedText whole, string text, int start, int length, Brush brush, int index)
    {
        Rect box = whole.BuildHighlightGeometry(new Point(), start, length)?.Bounds ?? new Rect();
        Brush fill = brush.Clone();
        var size = new ScaleTransform(1, 1, box.Left + box.Width / 2, _size.Height / 2);
        var rotate = new RotateTransform(0, box.Left + box.Width / 2, _size.Height / 2);
        var shift = new TranslateTransform();
        var part = new TranslateTransform();
        _partShifts.Add(part);
        _partMiddles.Add(new Point(box.Left + box.Width / 2, _size.Height / 2));
        var visual = new DrawingVisual { Transform = new TransformGroup { Children = { size, rotate, shift, part } } };
        TextOptions.SetTextHintingMode(visual, TextHintingMode.Animated);
        string pieceText = text.Substring(start, length);
        void RenderPiece(ImageSource? emojiImg)
        {
            using DrawingContext dc = visual.RenderOpen();
            if (emojiImg != null)
            {
                double side = Math.Max(Math.Min(box.Width, _size.Height * 0.92), 11);
                double ex = box.Left + (box.Width - side) / 2;
                double ey = (_size.Height - side) / 2;
                dc.DrawImage(emojiImg, new Rect(ex, ey, side, side));
            }
            else
            {
                dc.DrawText(Format(pieceText, fill), new Point(box.Left, 0));
            }
        }
        if (IosEmoji.IsEmoji(pieceText))
        {
            ImageSource? img = IosEmoji.Get(pieceText, () => RenderPiece(IosEmoji.Get(pieceText)));
            RenderPiece(img);
        }
        else
        {
            RenderPiece(null);
        }
        cluster.Children.Add(visual);
        return new Piece(fill, size, shift, rotate, index);
    }

    string Fit(string text, double maxWidth)
    {
        if (double.IsInfinity(maxWidth) || Format(text, Brushes.White).WidthIncludingTrailingWhitespace <= maxWidth) return text;

        int[] starts = StringInfo.ParseCombiningCharacters(text);
        int kept = starts.Length - 1;
        string cut;
        do cut = text[..starts[kept]].TrimEnd() + Ellipsis;
        while (Format(cut, Brushes.White).WidthIncludingTrailingWhitespace > maxWidth && kept-- > 0);
        return cut;
    }

    static readonly FontFamily EmojiAwareFont = new("pack://application:,,,/Fonts/#SF Pro Text, SF Pro Text, Segoe UI Emoji, Segoe UI");

    FormattedText Format(string text, Brush fill) => new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
        new Typeface(EmojiAwareFont, FontStyles.Normal, FontWeights.Medium, FontStretches.Normal),
        FontSize * Math.Clamp(Settings.TextScale / 100.0, 0.75, 1.30), fill, VisualTreeHelper.GetDpi(this).PixelsPerDip);
}
