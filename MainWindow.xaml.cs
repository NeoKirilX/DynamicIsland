using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using static DynamicIsland.Motion;

namespace DynamicIsland;

public partial class MainWindow : Window
{
    enum View { Idle, Media, Timer, Stopwatch, Record, Volume, Charge, Headset, Focus, Toast, Notice, MediaBig, IdleBig, TimerBig, StopwatchBig, TimerSet, RecordBig, RecordSet, Menu, Settings, Look, Shelf, Weather, Place, Qr, Update, Lyrics, Notifications, Loading }

    enum Panel { None, Player, Timer, Stopwatch, TimerSet, Record, Menu, Settings, Look, Shelf, Weather, Place, Qr, Update, Lyrics, Notifications }

    readonly record struct PillShape(double Width, double Height, double Radius);

    static readonly Dictionary<View, PillShape> PillShapes = new()
    {
        [View.Idle] = new(118, 34, 17),
        [View.Media] = new(210, 34, 17),
        [View.Timer] = new(132, 34, 17),
        [View.Stopwatch] = new(132, 34, 17),
        [View.Record] = new(132, 34, 17),
        [View.Volume] = new(250, 34, 17),
        [View.Charge] = new(230, 34, 17),
        [View.Headset] = new(320, 64, 29),
        [View.Focus] = new(236, 34, 17),
        [View.Toast] = new(340, 68, 30),
        [View.Notice] = new(320, 64, 29),
        [View.MediaBig] = new(380, PlayerHeight, 40),
        [View.IdleBig] = new(320, 164, 38),
        [View.TimerBig] = new(368, 96, 32),
        [View.StopwatchBig] = new(378, 96, 32),
        [View.TimerSet] = new(320, 296, 38),
        [View.RecordBig] = new(370, 96, 32),
        [View.RecordSet] = new(320, 92, 40),
        [View.Menu] = new(316, 390, 34),
        [View.Settings] = new(386, 410, 34),
        [View.Look] = new(436, LookHeight, 34),
        [View.Shelf] = new(380, 136, 34),
        [View.Weather] = new(340, 190, 34),
        [View.Place] = new(320, 200, 34),
        [View.Qr] = new(430, 220, 34),
        [View.Update] = new(320, 150, 34),
        [View.Lyrics] = new(416, 215, 34),
        [View.Notifications] = new(416, 430, 34),
        [View.Loading] = new(118, 34, 17),
    };

    readonly record struct MediaSpot(
        double CoverLeft, double CoverTop, double CoverSize,
        double BarsRight, double BarsCenterY, double BarsWidth, double BarsHeight, double BarsOpen)
    {
        public double[] Values => [CoverLeft, CoverTop, CoverSize, BarsRight, BarsCenterY, BarsWidth, BarsHeight, BarsOpen];
    }

    static readonly Dictionary<View, MediaSpot> MediaSpots = new()
    {
        [View.Media] = new(7, 6, 22, 13, 17, 21, 16, 0),
        [View.Toast] = new(12, 12, 44, 20, 34, 23, 20, 0),
        [View.MediaBig] = new(20, 20, 64, 22, 52, 38, 26, 1),
    };

    static readonly View[] MenuPages = [View.Settings, View.Look, View.Notifications, View.TimerSet, View.TimerBig, View.RecordSet, View.RecordBig, View.Shelf, View.Weather, View.Qr];

    static readonly View[] SettingsPages = [View.Update, View.Lyrics, View.Notifications];

    static readonly View[] WeatherPages = [View.Place];

    const double HostWidth = 620, HostHeight = 592;
    const double CompactMaxHeight = 40;
    const double BarelyVisible = 0.05;
    const double IntroScale = 0.3, IntroOffset = -50;
    const int FullscreenCheckTicks = 5, ClockUpdateTicks = 10, HeadsetReadTicks = 300, UpdateCheckTicks = 12000;
    static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(100);
    static readonly TimeSpan PausedMediaLinger = TimeSpan.FromSeconds(30);
    static readonly TimeSpan CollapseDelay = TimeSpan.FromMilliseconds(550);
    static readonly TimeSpan LongCollapseDelay = TimeSpan.FromSeconds(2.5);
    static readonly TimeSpan AwayDuration = TimeSpan.FromSeconds(5);

    readonly Dictionary<View, FrameworkElement> _views, _backdrops;
    readonly SolidColorBrush _dim, _orange, _green, _red, _indigo;
    readonly AudioService _audio = new();
    readonly MediaService _media;
    readonly LyricsService _lyrics = new();
    readonly NetworkService _network;
    NotificationInterceptor? _notificationInterceptor;
    readonly Updater _updater = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly DispatcherTimer _ticker = new() { Interval = TickInterval };
    readonly DelayedAction _transientTimeout, _collapseTimeout, _awayTimeout;
    readonly View? _forcedView;
    readonly double _forcedTimerSeconds;
    readonly int _forcedHeadsetCharge;

    View _view = View.Idle;
    View? _transientView;
    Panel _panel;
    DateTime _panelOpenedAt = DateTime.MinValue;
    bool _hovered, _pressed, _hiddenByFullscreen, _sentAway, _updateBadgeAvailable;
    Version? _notifiedUpdateVersion;
    IntPtr _hwnd;
    int _ticks;

    public MainWindow()
    {
        InitializeComponent();
        Width *= LargestScale / 100.0;
        Height = Height * LargestScale / 100.0 + LargestGap;

        _dim = BrushResource("Dim");
        _orange = BrushResource("Orange");
        _green = BrushResource("Green");
        _red = BrushResource("Red");
        _indigo = BrushResource("Indigo");

        _views = new()
        {
            [View.Idle] = IdleView,
            [View.Media] = MediaView,
            [View.Timer] = TimerView,
            [View.Stopwatch] = StopwatchView,
            [View.Record] = RecordView,
            [View.Volume] = VolumeView,
            [View.Charge] = ChargeView,
            [View.Headset] = HeadsetView,
            [View.Focus] = FocusView,
            [View.Toast] = ToastView,
            [View.Notice] = NoticeView,
            [View.MediaBig] = MediaBigView,
            [View.IdleBig] = IdleBigView,
            [View.TimerBig] = TimerBigView,
            [View.StopwatchBig] = StopwatchBigView,
            [View.TimerSet] = TimerSetView,
            [View.RecordBig] = RecordBigView,
            [View.RecordSet] = RecordSetView,
            [View.Menu] = MenuView,
            [View.Settings] = SettingsView,
            [View.Look] = LookView,
            [View.Shelf] = ShelfView,
            [View.Weather] = WeatherView,
            [View.Place] = PlaceView,
            [View.Qr] = QrView,
            [View.Update] = UpdatePage,
            [View.Lyrics] = LyricsPage,
            [View.Notifications] = NotificationsPage,
            [View.Loading] = LoadingView,
        };
        _backdrops = new()
        {
            [View.Media] = MiniWash,
            [View.MediaBig] = MediaBigBackdrop,
            [View.IdleBig] = ClockGlow,
            [View.RecordBig] = RecordBackdrop,
            [View.Weather] = WeatherBackdrop,
        };
        _spotSprings = [_coverLeft, _coverTop, _coverSize, _barsRight, _barsCenterY, _barsWidth, _barsHeight, _barsOpen];
        _springs =
        [
            _width, _height, _radius, _notchBlend, _scale, _offsetY, _userScale, _topGap, _bubbleSplit, _bubbleScale, _bubbleRecord, _bubbleTimer, _bubbleStopwatch, _bubbleShelf, _bubbleUpdate, _shelfBubbleWidth, _timerBubbleWidth, _stopwatchBubbleWidth, _recordBubbleWidth,
            _shelfScroll, _lookScroll, _settingsScroll, _updateNotesScroll, _volumeOvershoot, _leanX, _leanExpandLeft, _leanExpandRight, _coverScale, _coverSnapX, _coverSnapY, _lyricSnapX, _lyricSnapY,
            _pullHandleAlpha, _pullHandleWidth, _pullHandleHeight, _pullHandleOffsetY, _pullHandleDriftX, .. _spotSprings,
        ];
        _timerTint = new SolidColorBrush(_orange.Color);
        _recordTint = new SolidColorBrush(_red.Color);
        _lyricBlock = LyricA;

        _forcedView = Enum.TryParse(Argument("--view"), true, out View forced) ? forced : null;
        _forcedTimerSeconds = double.TryParse(Argument("--timer"), NumberStyles.Float, CultureInfo.InvariantCulture, out double seconds) ? seconds : 0;
        _forcedHeadsetCharge = int.TryParse(Argument("--headset"), out int charge) ? Math.Clamp(charge, 0, 100) : Headset.Unknown;

        _shapeLoop = new FrameLoop(AdvanceShape);
        _glass = new Glass(this);
        _eqLoop = new FrameLoop(AdvanceEq, EqFrameSeconds);
        _seekLoop = new FrameLoop(AdvanceSeek);
        _partLoop = new FrameLoop(AdvanceLyricParting);
        _transientTimeout = new DelayedAction(EndTransient);
        _collapseTimeout = new DelayedAction(Collapse);
        _awayTimeout = new DelayedAction(ReturnFromAway);
        _overshootTimeout = new DelayedAction(ReleaseVolumeOvershoot);
        _dragLeaveTimeout = new DelayedAction(OnDragLeft);
        _placeSearch = new DelayedAction(SearchPlaces);

        _media = new MediaService(Dispatcher);
        _media.Changed += OnMediaChanged;
        _lyrics.Changed += OnLyricsChanged;
        _network = new NetworkService(Dispatcher);
        _notificationInterceptor = new NotificationInterceptor(Dispatcher, (title, body) =>
        {
            if (!Settings.InterceptWindowsNotifications) return;
            Notify(Glyph.Bell, Brushes.White, string.IsNullOrEmpty(title) ? "Уведомление" : title, body);
        });
        if (Settings.InterceptWindowsNotifications)
        {
            _ = _notificationInterceptor.StartAsync();
        }
        _network.Changed += OnNetworkChanged;
        _updater.Changed += RefreshUpdatePage;
        _shelf = new Shelf(Dispatcher);
        _shelf.Changed += SyncShelf;
        _shelf.PictureLoaded += OnShelfPictureLoaded;
        _obs.Changed += OnObsChanged;
        _obs.Saved += OnRecordingSaved;
        _weather.Changed += () => Dispatcher.InvokeAsync(SyncWeather);

        PrepareViews();
        PrepareWeatherHours();
        InitLanguageMenu();
        ApplyLocalization();
        ApplyTimerTint();
        ApplyRecordTint();
        TuneDragSprings(false);
        _ticker.Tick += (_, _) => OnTick();
        Loaded += OnLoaded;
        Deactivated += OnDeactivated;
        Microsoft.Win32.SystemEvents.PowerModeChanged += OnPowerModeChanged;
        Closed += (_, _) => Microsoft.Win32.SystemEvents.PowerModeChanged -= OnPowerModeChanged;
    }

    void OnPowerModeChanged(object sender, Microsoft.Win32.PowerModeChangedEventArgs e)
    {
        if (e.Mode == Microsoft.Win32.PowerModes.Resume)
            Dispatcher.InvokeAsync(CheckAlarmsAfterSleep);
    }

    void PrepareViews()
    {
        foreach (FrameworkElement view in _views.Values)
        {
            view.RenderTransformOrigin = new Point(0.5, 0.5);
            view.RenderTransform = CreateViewTransforms();
            view.Visibility = Visibility.Collapsed;
            view.Opacity = 0;
        }
        foreach (FrameworkElement backdrop in _backdrops.Values)
        {
            backdrop.Visibility = Visibility.Collapsed;
            backdrop.Opacity = 0;
        }
        IdleView.Visibility = Visibility.Visible;
        IdleView.Opacity = 1;

        Shared.RenderTransform = CreateViewTransforms();
        ArtSpot.Clip = Squircle.Of(new Rect(0, 0, FullCoverSize, FullCoverSize), CoverRadius);
        ArtGlow.Fill = _artGlowBrush;
        ArtRing.Accent = _accentBrush;
        LyricBox.CacheMode = _lyricCache;
        Eq.Fill = _accentBrush;
        Eq.Dots = Settings.Dots;
        SeekLines.Accent = _accentBrush;
        SeekPlain.Glow = SeekLines.Glow = Settings.SeekGlow;
        PlayerMatrix.Rounding = PillShapes[View.MediaBig].Radius;
        SyncBackdrop();
        SyncTimerPresets();
        foreach (FrameworkElement icon in new FrameworkElement[] { PlayIcon, PauseIcon, TimerPlayIcon, TimerPauseIcon })
        {
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            icon.RenderTransform = new ScaleTransform(1, 1);
        }
    }

    bool IsMediaActive => _media.HasTrack && (_media.IsPlaying || DateTime.UtcNow - _lastPlayedAt < PausedMediaLinger);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.HideFromTaskSwitcher(_hwnd);
        Native.RegisterShellHook(_hwnd);
        Native.RegisterDeviceNotifications(_hwnd);
        HwndSource.FromHwnd(_hwnd).AddHook(OnShellMessage);
        try
        {
            foreach (var d in System.IO.DriveInfo.GetDrives())
            {
                if (d.IsReady) _knownDrives.Add(d.Name);
            }
        }
        catch {}
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        ApplyShape();
        ScheduleDisplayRelayout();
    }

    static string? Argument(string name)
    {
        string[] args = Environment.GetCommandLineArgs();
        int at = Array.IndexOf(args, name);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    SolidColorBrush BrushResource(string key) => (SolidColorBrush)FindResource(key);

    const int WM_DEVICECHANGE = 0x0219;
    const int DBT_DEVICEARRIVAL = 0x8000;
    const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    readonly HashSet<string> _knownDrives = new(StringComparer.OrdinalIgnoreCase);
    DateTime _lastDeviceArrivalNotify = DateTime.MinValue;
    DateTime _lastDeviceRemovalNotify = DateTime.MinValue;

    void OnDeviceArrival()
    {
        Dispatcher.InvokeAsync(async () =>
        {
            await Task.Delay(600);
            if (!Settings.NotifyDrive) return;
            try
            {
                var currentDrives = System.IO.DriveInfo.GetDrives();
                bool foundNewLetter = false;
                foreach (var d in currentDrives)
                {
                    if (!_knownDrives.Contains(d.Name))
                    {
                        _knownDrives.Add(d.Name);
                        foundNewLetter = true;
                        string label = "";
                        string sizeStr = "";
                        try
                        {
                            if (d.IsReady)
                            {
                                label = string.IsNullOrWhiteSpace(d.VolumeLabel) ? "Накопитель" : d.VolumeLabel;
                                double gb = d.TotalSize / (1024.0 * 1024 * 1024);
                                sizeStr = gb >= 1 ? $" · {gb:F1} ГБ" : $" · {d.TotalSize / (1024 * 1024)} МБ";
                            }
                        }
                        catch {}
                        if (string.IsNullOrEmpty(label)) label = "Новый накопитель";
                        string driveLetter = d.Name.TrimEnd('\\');
                        _lastDeviceArrivalNotify = DateTime.UtcNow;
                        Notify(Glyph.Folder, _orange, label, $"{driveLetter}{sizeStr} подключен", 4);
                    }
                }

                // If device arrival fired (e.g. USB flash drive with RAW/unassigned partitions), but no standard drive letter appeared:
                // Skip if an audio device just switched (headset/mic/speakers trigger DBT_DEVICEARRIVAL too).
                if (!foundNewLetter && (DateTime.UtcNow - _lastDeviceArrivalNotify).TotalSeconds > 2.0
                    && (DateTime.UtcNow - _lastAudioSwitchAt).TotalSeconds > 2.5)
                {
                    _lastDeviceArrivalNotify = DateTime.UtcNow;
                    Notify(Glyph.Folder, _orange, "Устройство подключено", "Внешний накопитель или USB", 4);
                }
            }
            catch {}
        });
    }

    void OnDeviceRemoval()
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!Settings.NotifyDrive) return;
            try
            {
                var currentDrives = new HashSet<string>(System.IO.DriveInfo.GetDrives().Select(d => d.Name), StringComparer.OrdinalIgnoreCase);
                var removed = _knownDrives.Where(d => !currentDrives.Contains(d)).ToList();
                if (removed.Count > 0)
                {
                    foreach (var name in removed)
                    {
                        _knownDrives.Remove(name);
                        _lastDeviceRemovalNotify = DateTime.UtcNow;
                        Notify(Glyph.Folder, BrushResource("Dim"), "Накопитель извлечен", name.TrimEnd('\\'), 3);
                    }
                }
                else if ((DateTime.UtcNow - _lastDeviceRemovalNotify).TotalSeconds > 2.0
                    && (DateTime.UtcNow - _lastAudioSwitchAt).TotalSeconds > 2.5)
                {
                    _lastDeviceRemovalNotify = DateTime.UtcNow;
                    Notify(Glyph.Folder, BrushResource("Dim"), "Устройство отключено", "Внешний накопитель или USB", 3);
                }
            }
            catch {}
        });
    }

    double BubbleExtraWidth()
    {
        if (!Settings.Notch) return 0;
        double sum = 0;
        int count = 0;
        if (_obs.Recording && _view != View.Record) { sum += _recordBubbleWidth.Target; count++; }
        if (_countdown.IsActive && _view != View.Timer) { sum += _timerBubbleWidth.Target; count++; }
        if (IsStopwatchActive && _view != View.Stopwatch) { sum += _stopwatchBubbleWidth.Target; count++; }
        if (_updateBadgeAvailable && _view != View.Update) { sum += 56; count++; }
        if (_shelf.Items.Count > 0) { sum += _shelfBubbleWidth.Target; count++; }
        if (count == 0) return 0;
        return sum - ((count - 1) * BubbleOverlap) + 12;
    }

    IntPtr OnShellMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_DEVICECHANGE)
        {
            int wp = wParam.ToInt32();
            if (wp == DBT_DEVICEARRIVAL) OnDeviceArrival();
            else if (wp == DBT_DEVICEREMOVECOMPLETE) OnDeviceRemoval();
        }
        else if (msg == 0x007E) // WM_DISPLAYCHANGE
        {
            ScheduleDisplayRelayout();
        }

        switch (Native.MediaKeyOf(msg, wParam, lParam))
        {
            case Native.MediaKey.VolumeUp when IsVolumeAtLimit(true):
                OvershootVolume(true);
                break;
            case Native.MediaKey.VolumeDown when IsVolumeAtLimit(false):
                OvershootVolume(false);
                break;
            case Native.MediaKey.NextTrack:
                RememberSkip(1);
                NextIcon.Play();
                break;
            case Native.MediaKey.PreviousTrack:
                RememberSkip(-1);
                PrevIcon.Play();
                break;
        }
        return IntPtr.Zero;
    }

    async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ClampPositionsToScreen();
        CenterOnScreen();
        SystemEvents.DisplaySettingsChanged += (_, _) => ScheduleDisplayRelayout();
        UpdateClock();
        UpdateSwitches(false);
        RefreshLookPage();
        RefreshUpdatePage();
        SyncAccent(false);
        SyncShelf();
        SyncRecord();
        SyncWeather();
        Safely(PollSystemStats);
        SyncGlass(false);
        PlayIntro();
        _ticker.Start();
        if (_forcedTimerSeconds > 0) StartTimer(TimeSpan.FromSeconds(_forcedTimerSeconds));
        _ = _updater.CheckAsync();
        if (_forcedHeadsetCharge >= 0)
            ShowHeadset("AirPods Pro", Enum.TryParse(Argument("--gadget"), true, out Gadget.Model model) ? model : Gadget.Model.Earbuds,
                _forcedHeadsetCharge, _forcedHeadsetCharge <= HeadsetLowPercent);

        try { await _media.StartAsync(); }
        catch (Exception ex) { App.Log(ex); }
        try { await _network.StartAsync(); }
        catch (Exception ex) { App.Log(ex); }
        _obs.Start();
    }

    public void ClampPositionsToScreen()
    {
        double screenW = SystemParameters.PrimaryScreenWidth;
        double screenH = SystemParameters.PrimaryScreenHeight;
        double size = _userScale != null ? Math.Max(_userScale.Value, MinScale) : (Settings.Scale / 100.0);
        double pillW = (_width != null ? Math.Max(_width.Value, MinPillSize) : 172) * size;
        double pillH = (_height != null ? Math.Max(_height.Value, MinPillSize) : 34) * size;

        int minX, maxX;
        switch (Settings.IslandAlign)
        {
            case IslandAlign.Left:
                minX = 0;
                maxX = (int)Math.Max(screenW - pillW, 0);
                break;
            case IslandAlign.Right:
                minX = -(int)Math.Max(screenW - pillW, 0);
                maxX = 0;
                break;
            default: // Center
                int maxRange = (int)Math.Max((screenW - pillW) / 2.0, 0);
                minX = -maxRange;
                maxX = maxRange;
                break;
        }

        Settings.PosX = Math.Clamp(Settings.PosX, minX, maxX);
        Settings.PosY = Math.Clamp(Settings.PosY, 0, (int)Math.Max(screenH - pillH, 0));

        if (PosXSlider != null)
        {
            PosXSlider.Minimum = minX;
            PosXSlider.Maximum = maxX;
            PosXSlider.Set(Settings.PosX, LookView?.IsVisible ?? false);
        }
        if (PosYSlider != null)
        {
            PosYSlider.Minimum = 0;
            PosYSlider.Maximum = (int)Math.Max(screenH - pillH, 0);
            PosYSlider.Set(Settings.PosY, LookView?.IsVisible ?? false);
        }
    }

    public void CenterOnScreen() => RepositionWindow();

    async void ScheduleDisplayRelayout()
    {
        await Dispatcher.InvokeAsync(() =>
        {
            ClampPositionsToScreen();
            CenterOnScreen();
            UpdateTargets();
        });
        await Task.Delay(180);
        await Dispatcher.InvokeAsync(() =>
        {
            ClampPositionsToScreen();
            CenterOnScreen();
            UpdateTargets();
            _pointerLyric?.Reshape();
        });
    }

    public void RepositionWindow()
    {
        double screenW = SystemParameters.PrimaryScreenWidth;
        double size = _userScale != null ? Math.Max(_userScale.Value, MinScale) : (Settings.Scale / 100.0);
        double targetLeft = Settings.IslandAlign switch
        {
            IslandAlign.Left => Settings.PosX - (Width - HostWidth * size) / 2.0,
            IslandAlign.Right => (screenW + Settings.PosX) - (Width + HostWidth * size) / 2.0,
            _ => (screenW - Width) / 2.0 + Settings.PosX
        };
        Left = targetLeft;
        Top = Settings.PosY * (1 - (_notchBlend?.Value ?? (Settings.Notch ? 1 : 0)));
        _glass?.Place();
    }

    void PlayIntro()
    {
        _scale.Value = IntroScale;
        _offsetY.Value = IntroOffset;
        Root.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(260)));
        UpdateView();
        UpdateTargets();
    }

    void Exit()
    {
        _ticker.Stop();
        _alarm.Stop();
        _pointerLyric?.ShowLine("", 0, 0);
        _glass.Hide();
        var fade = new DoubleAnimation(0, Ms(220));
        fade.Completed += (_, _) => Application.Current.Shutdown();
        Root.BeginAnimation(OpacityProperty, fade);
        _scale.Target = _bubbleScale.Target = 0.5;
        StartShapeLoop();
    }

    static void Safely(Action step)
    {
        try
        {
            step();
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    void OnTick()
    {
        _ticks++;
        Safely(PollVolume);
        if (_ticks % HeadsetReadTicks == 1)
        {
            Safely(() => ReadHeadset(_audio.Device));
            Safely(ReadMouseBattery);
        }
        Safely(() => UpdateLyric());
        Safely(UpdatePointerLyric);
        Safely(UpdateTimer);
        Safely(UpdateRecord);
        if (_ticks % FullscreenCheckTicks == 0)
        {
            Safely(CheckFullscreen);
            Safely(PollDoNotDisturb);
        }
        if (_ticks % ClockUpdateTicks == 0)
        {
            Safely(UpdateClock);
            Safely(PollPower);
            Safely(PollSystemStats);
            _ = _weather.RefreshAsync();
            Safely(StayOnTop);
            if (_media.IsPlaying) _lastPlayedAt = DateTime.UtcNow;
            Safely(UpdateView);
        }
        if (_ticks % UpdateCheckTicks == 0) _ = _updater.CheckAsync();
    }

    View TargetView()
    {
        View target = _forcedView ?? _panel switch
        {
            Panel.Menu => View.Menu,
            Panel.Settings => View.Settings,
            Panel.Look => View.Look,
            Panel.Notifications => View.Notifications,
            Panel.Update => View.Update,
            Panel.Lyrics => View.Lyrics,
            Panel.Shelf => View.Shelf,
            Panel.Weather => View.Weather,
            Panel.Place => View.Place,
            Panel.Qr => View.Qr,
            Panel.TimerSet => View.TimerSet,
            Panel.Record => _obs.Recording ? View.RecordBig : View.RecordSet,
            Panel.Timer when _countdown.IsActive => View.TimerBig,
            Panel.Stopwatch when IsStopwatchActive => View.StopwatchBig,
            Panel.Stopwatch => View.TimerSet,
            Panel.Timer or Panel.Player => _media.HasTrack ? View.MediaBig : View.IdleBig,
            _ => _transientView ?? (_updater.State == Updater.Stage.Loading ? View.Loading
                : IsMediaActive ? View.Media : _obs.Recording ? View.Record : _countdown.IsActive ? View.Timer : IsStopwatchActive ? View.Stopwatch : View.Idle),
        };
        return target == View.Toast && !_media.HasTrack ? View.Idle : target;
    }

    void UpdateView()
    {
        View target = TargetView();
        bool changed = target != _view;
        if (changed) MorphTo(target);

        SyncEq();
        SyncRim();
        SyncCover();
        if (!changed) return;
        if (target == View.MediaBig) StartSeekLoop();
        if (target == View.Media) UpdateLyric(true);
    }

    void MorphTo(View target)
    {
        View previous = _view;
        PillShape from = ShapeOf(previous);
        _view = target;
        if (target == View.MediaBig) UpdatePlayerLyrics(true);
        else ShowLyricsPlaceholder(false);
        PillShape to = ShapeOf(target);
        bool growing = to.Width * to.Height >= from.Width * from.Height;
        _width.Tune(growing ? 330 : 260, growing ? 22 : 27);
        _height.Tune(growing ? 220 : 400, growing ? 22 : 33);
        foreach (Spring spring in _spotSprings) spring.Tune(_height.Stiffness, _height.Damping);

        _morphing = true;
        SwitchView(_views[target], MenuDirection(previous, target));
        SwitchBackdrop(target);
        if (target == View.IdleBig) Safely(PollSystemStats);
        if (target == View.Place) BeginTyping();
        else if (previous == View.Place) EndTyping();
        MoveMediaSpot(previous, target, to);
        UpdateTargets();
    }

    void MoveMediaSpot(View from, View to, PillShape size)
    {
        bool had = MediaSpots.ContainsKey(from), has = MediaSpots.TryGetValue(to, out MediaSpot spot);
        if (has)
        {
            bool fresh = IsHidden(Shared);
            double[] places = spot.Values;
            for (int i = 0; i < _spotSprings.Length; i++)
            {
                if (fresh) _spotSprings[i].Snap(places[i]);
                else _spotSprings[i].Target = places[i];
            }
        }
        ArtSpot.Cursor = to == View.MediaBig ? Cursors.Hand : null;
        if (has == had) return;

        ScaleTransform scale = FadeScaleOf(Shared);
        scale.CenterX = HostWidth / 2;
        scale.CenterY = (has ? size : ShapeOf(from)).Height / 2;
        if (has) FadeIn(Shared);
        else FadeOut(Shared);
    }

    static int MenuDirection(View from, View to) =>
        IsPageOf(from, to) ? 1 : IsPageOf(to, from) ? -1 : 0;

    static bool IsPageOf(View parent, View page) =>
        parent == View.Menu && MenuPages.Contains(page) || parent == View.Settings && SettingsPages.Contains(page)
        || parent == View.Weather && WeatherPages.Contains(page);

    bool HasIdleWeather => Settings.Weather && _weather.Now != null;

    PillShape ShapeOf(View view) => view switch
    {
        View.Idle => PillShapes[view] with { Width = (HasIdleWeather ? 172 : 118) + BubbleExtraWidth() },
        View.Media => PillShapes[view] with { Width = _compactMediaWidth + BubbleExtraWidth() },
        View.Timer => PillShapes[view] with { Width = (_countdown.Remaining.TotalHours >= 1 ? 156 : 132) + BubbleExtraWidth() },
        View.Stopwatch => PillShapes[view] with { Width = (_stopwatch.Elapsed.TotalHours >= 1 ? 156 : 132) + BubbleExtraWidth() },
        View.Record => PillShapes[view] with { Width = PillShapes[view].Width + BubbleExtraWidth() },
        View.TimerBig => PillShapes[view] with { Width = _countdown.Remaining.TotalHours >= 1 ? 368 : 340 },
        View.StopwatchBig => PillShapes[view] with { Width = _stopwatch.Elapsed.TotalHours >= 1 ? 378 : 352 },
        View.RecordBig => PillShapes[view] with { Width = _obs.Elapsed.TotalHours >= 1 ? 376 : 350 },
        View.MediaBig when _playerHasLyricRoom => PillShapes[view] with { Height = PlayerHeight + PlayerLyricsHeight },
        View.RecordSet => PillShapes[view] with { Width = RecordSetView.Width },
        View.TimerSet => PillShapes[view] with { Height = _clockMode == 0 ? 258 : _clockMode == 1 ? 212 : 296 },
        View.Update => PillShapes[view] with { Height = UpdatePage.Height },
        View.Weather => PillShapes[view] with { Height = WeatherView.Height },
        View.Place => PillShapes[view] with { Height = PlaceView.Height },
        View.Look => PillShapes[view] with { Height = LookView.Height },
        View.Notifications => PillShapes[view] with { Height = NotificationsPage.Height },
        _ => PillShapes[view],
    };

    void ShowTransient(View view, double seconds, bool force = false)
    {
        if (force) _panel = Panel.None;
        else if (_panel != Panel.None || _hiddenByFullscreen || _sentAway) return;
        _transientView = view;
        _transientTimeout.Start(TimeSpan.FromSeconds(seconds));
        UpdateView();
    }

    void EndTransient()
    {
        _transientView = null;
        SilenceAlarm();
        UpdateView();
    }

    void SelectPanel(Panel panel)
    {
        if (panel != Panel.Settings) LangMenu.Close(false);
        _panel = panel;
        _panelOpenedAt = DateTime.UtcNow;
        _transientView = null;
        _transientTimeout.Cancel();
        SilenceAlarm();
    }

    void ShowPanel(Panel panel)
    {
        if (panel == Panel.None) FoldLookTiles();
        if (panel != Panel.Settings) LangMenu.Close(false);
        _panel = panel;
        _panelOpenedAt = DateTime.UtcNow;
        UpdateView();
    }

    void Collapse()
    {
        if (_hovered || _pickingFiles || IsTyping) return;
        FoldLookTiles();
        ShowPanel(Panel.None);
    }

    void ReturnFromAway()
    {
        _sentAway = false;
        UpdateTargets();
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_view == View.Look || _panel == Panel.Look)
        {
            if (e.Key is Key.LeftShift or Key.RightShift)
            {
                RefreshLookPage();
            }
            bool shift = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 || Native.IsShiftDown;
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            int step = ctrl ? 50 : shift ? 1 : 10;
            switch (e.Key)
            {
                case Key.Left: Settings.PosX -= step; ApplyLook(); CheckCoordinateSafety(); e.Handled = true; break;
                case Key.Right: Settings.PosX += step; ApplyLook(); CheckCoordinateSafety(); e.Handled = true; break;
                case Key.Up: Settings.PosY -= step; ApplyLook(); CheckCoordinateSafety(); e.Handled = true; break;
                case Key.Down: Settings.PosY += step; ApplyLook(); CheckCoordinateSafety(); e.Handled = true; break;
            }
        }
    }

    protected override void OnKeyUp(KeyEventArgs e)
    {
        base.OnKeyUp(e);
        if (_view == View.Look || _panel == Panel.Look)
        {
            if (e.Key is Key.LeftShift or Key.RightShift)
            {
                RefreshLookPage();
            }
        }
    }
}
