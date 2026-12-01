using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;

namespace DynamicIsland;

public partial class MainWindow : Window
{
    enum ViewMode { Idle, Media, Notice, IdleBig, MediaBig, Menu }

    readonly LinuxMediaService _media = new();
    readonly WeatherService _weather = new();
    readonly Updater _updater = new();
    readonly LinuxNotificationService _notifs;
    readonly DispatcherTimer _ticker = new() { Interval = TimeSpan.FromMilliseconds(250) };
    readonly DispatcherTimer _anim = new() { Interval = TimeSpan.FromMilliseconds(16) };

    readonly Spring _width = new(172, 260, 24);
    readonly Spring _height = new(34, 260, 24);
    readonly Spring _radius = new(17, 260, 24);

    ViewMode _mode = ViewMode.Idle;
    bool _expanded;
    bool _menuOpen;
    bool _updateBadgeAvailable;
    Version? _notifiedVersion;
    DateTime _noticeUntil = DateTime.MinValue;
    Action? _noticeAction;
    Point _dragStart;
    bool _dragging;
    int _ticks;

    public MainWindow()
    {
        InitializeComponent();

        _notifs = new LinuxNotificationService((title, body) =>
        {
            ShowNotice(title, body, 3.5);
        });

        _media.Changed += () => Dispatcher.UIThread.Post(SyncMedia);
        _weather.Changed += () => Dispatcher.UIThread.Post(SyncWeather);
        _updater.Changed += () => Dispatcher.UIThread.Post(SyncUpdater);

        _ticker.Tick += async (_, _) => await OnTickAsync();
        _anim.Tick += (_, _) => AdvanceAnim();
        Opened += OnWindowOpened;
    }

    void OnWindowOpened(object? sender, EventArgs e)
    {
        Reposition();
        _media.Start();
        _notifs.Start();
        _ticker.Start();
        _ = _weather.RefreshAsync();
        _ = _updater.CheckAsync();
        SyncMenuLabels();
    }

    void Reposition()
    {
        var screen = Screens.Primary;
        if (screen == null) return;
        var area = screen.WorkingArea;
        double scale = screen.Scaling;
        double screenW = area.Width / scale;

        double x = Settings.IslandAlign switch
        {
            IslandAlign.Left => Settings.PosX,
            IslandAlign.Right => screenW - Width + Settings.PosX,
            _ => (screenW - Width) / 2.0 + Settings.PosX,
        };
        int y = Settings.Notch ? 0 : Settings.PosY;
        Position = new PixelPoint((int)(x * scale), (int)(y * scale));
    }

    async Task OnTickAsync()
    {
        _ticks++;
        var now = DateTime.Now;
        IdleClock.Text = BigClock.Text = now.ToString("HH:mm");
        BigDate.Text = now.ToString("dddd, d MMMM");

        if (_mode == ViewMode.Notice && DateTime.UtcNow >= _noticeUntil)
        {
            _noticeAction = null;
            UpdateMode();
        }

        if (_media.HasTrack && _media.Duration > TimeSpan.Zero)
        {
            SeekBar.Value = Math.Clamp(_media.LivePosition.TotalSeconds / _media.Duration.TotalSeconds, 0, 1);
        }

        if (_ticks % 4 == 0)
        {
            var (vol, muted, switched) = await LinuxAudioService.PollAsync();
            InfoVolText.Text = muted ? "🔇 Выкл" : $"🔊 {vol}%";
            if (!string.IsNullOrEmpty(switched)) ShowNotice("Аудиоустройство", switched, 3.0);

            if (Settings.SystemStats)
            {
                int cpu = LinuxSystemService.ReadCpuPercent();
                var (used, total, _, _) = LinuxSystemService.ReadMemory();
                InfoCpuText.IsVisible = InfoRamText.IsVisible = true;
                InfoCpuText.Text = $"CPU {cpu}%";
                InfoRamText.Text = $"RAM {used:0.#}/{total:0}G";
            }
            else
            {
                InfoCpuText.IsVisible = InfoRamText.IsVisible = false;
            }

            var (hasBat, pct, plugged) = LinuxSystemService.ReadBattery();
            InfoBatText.IsVisible = hasBat;
            if (hasBat) InfoBatText.Text = (plugged ? "⚡ " : "🔋 ") + pct + "%";
        }

        if (_ticks % 4800 == 0) _ = _updater.CheckAsync(); // 20 min
        if (_ticks % 120 == 0) _ = _weather.RefreshAsync();
    }

    void SyncMedia()
    {
        CompactTitle.Text = _media.HasTrack
            ? (Settings.ShowTrackArtist && _media.Artist.Length > 0 ? $"{_media.Title} • {_media.Artist}" : _media.Title)
            : "";
        BigTitle.Text = _media.Title.Length > 0 ? _media.Title : "No Track";
        BigArtist.Text = _media.Artist;
        CompactArt.Source = BigArt.Source = _media.Art;
        PlayPauseBtn.Content = _media.IsPlaying ? "⏸" : "▶";
        CompactEq.IsVisible = Settings.CompactEqualizer && _media.IsPlaying;

        SyncPlayerChips();
        if (_mode != ViewMode.Notice) UpdateMode();
    }

    void SyncPlayerChips()
    {
        PlayerSessionsRow.Children.Clear();
        if (_media.Sessions.Count < 2)
        {
            PlayerSessionsRow.IsVisible = false;
            return;
        }
        PlayerSessionsRow.IsVisible = true;
        foreach (var s in _media.Sessions.Take(4))
        {
            var btn = new Button
            {
                Content = (s.IsPlaying ? "● " : "○ ") + s.Name,
                FontSize = 11,
                Padding = new Thickness(8, 3),
                CornerRadius = new CornerRadius(10),
                Background = new SolidColorBrush(Color.FromArgb(s.IsActive ? (byte)0x40 : (byte)0x18, 255, 255, 255)),
                Foreground = s.IsActive ? Brushes.White : new SolidColorBrush(Color.FromArgb(180, 255, 255, 255)),
            };
            string id = s.Id;
            btn.Click += (_, e) =>
            {
                if (e.Source == btn) _media.ActivatePlayer(id);
            };
            btn.DoubleTapped += (_, _) => _media.TogglePlayer(id);
            PlayerSessionsRow.Children.Add(btn);
        }
    }

    void SyncWeather()
    {
        if (_weather.Now is { } w)
        {
            string t = $"{w.Degrees}°";
            IdleWeather.Text = t;
            IdleWeather.IsVisible = Settings.Weather;
            InfoWeatherText.Text = $"☀ {t}";
            InfoWeatherText.IsVisible = Settings.Weather;
        }
    }

    void SyncUpdater()
    {
        if (_updater.State == Updater.Stage.Available)
        {
            _updateBadgeAvailable = true;
            MenuUpdateBtn.Content = $"Обновить до v{_updater.LatestVersion}";
            if (_notifiedVersion != _updater.LatestVersion)
            {
                _notifiedVersion = _updater.LatestVersion;
                ShowNotice("Доступно обновление", $"v{_updater.LatestVersion}", 9.0, "Обновить", async () =>
                {
                    if (await _updater.InstallAsync()) Close();
                });
            }
        }
        else if (_updater.State == Updater.Stage.Latest)
        {
            _updateBadgeAvailable = false;
            MenuUpdateBtn.Content = "Установлена последняя версия";
        }
        else if (_updater.State == Updater.Stage.Loading)
        {
            _updateBadgeAvailable = false;
            MenuUpdateBtn.Content = $"Загрузка {_updater.Percent}%...";
        }
        SideBubble.IsVisible = _updateBadgeAvailable && !_expanded && !_menuOpen;
    }

    void ShowNotice(string title, string text, double seconds, string? actionLabel = null, Action? action = null)
    {
        NoticeTitle.Text = title;
        NoticeText.Text = text;
        _noticeAction = action;
        NoticeActionBtn.Content = actionLabel ?? "";
        NoticeActionBtn.IsVisible = !string.IsNullOrEmpty(actionLabel) && action != null;
        _noticeUntil = DateTime.UtcNow.AddSeconds(seconds);
        SetMode(ViewMode.Notice);
    }

    void UpdateMode()
    {
        if (_menuOpen) SetMode(ViewMode.Menu);
        else if (_expanded) SetMode(_media.HasTrack ? ViewMode.MediaBig : ViewMode.IdleBig);
        else SetMode(_media.HasTrack ? ViewMode.Media : ViewMode.Idle);
    }

    void SetMode(ViewMode mode)
    {
        _mode = mode;
        IdleView.IsVisible = mode == ViewMode.Idle;
        MediaView.IsVisible = mode == ViewMode.Media;
        NoticeView.IsVisible = mode == ViewMode.Notice;
        IdleBigView.IsVisible = mode == ViewMode.IdleBig;
        MediaBigView.IsVisible = mode == ViewMode.MediaBig;
        MenuView.IsVisible = mode == ViewMode.Menu;

        SideBubble.IsVisible = _updateBadgeAvailable && mode is ViewMode.Idle or ViewMode.Media;

        (double w, double h, double r) = mode switch
        {
            ViewMode.Idle => (Settings.Weather && _weather.Now != null ? 172 : 118, 34, 17),
            ViewMode.Media => (Math.Clamp(220 + (CompactTitle.Text?.Length ?? 0) * 4.5, 220, Settings.MaxIslandWidth), 34, 17),
            ViewMode.Notice => (340, 64, 28),
            ViewMode.IdleBig => (330, 160, 34),
            ViewMode.MediaBig => (380, _media.Sessions.Count >= 2 ? 190 : 164, 34),
            ViewMode.Menu => (320, 290, 28),
            _ => (172, 34, 17),
        };
        _width.Target = w;
        _height.Target = h;
        _radius.Target = r;
        _anim.Start();
    }

    void AdvanceAnim()
    {
        const double dt = 0.016;
        bool moving = _width.Advance(dt) | _height.Advance(dt) | _radius.Advance(dt);
        Pill.Width = Math.Max(_width.Value, 34);
        Pill.Height = Math.Max(_height.Value, 34);
        double r = Math.Clamp(_radius.Value, 0, Math.Min(Pill.Width, Pill.Height) / 2.0);
        Pill.CornerRadius = Settings.Notch ? new CornerRadius(0, 0, r, r) : new CornerRadius(r);
        if (!moving) _anim.Stop();
    }

    void Pill_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var pt = e.GetCurrentPoint(this);
        if (pt.Properties.IsRightButtonPressed)
        {
            _menuOpen = !_menuOpen;
            _expanded = false;
            UpdateMode();
            return;
        }
        _dragStart = e.GetPosition(this);
        _dragging = true;
    }

    void Pill_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_dragging || !_media.HasTrack || _expanded || _menuOpen) return;
        double dx = e.GetPosition(this).X - _dragStart.X;
        if (Math.Abs(dx) > 12)
        {
            _width.Target = Math.Clamp(260 + Math.Min(Math.Abs(dx), 60), 220, Settings.MaxIslandWidth);
            _anim.Start();
        }
    }

    void Pill_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        double dx = e.GetPosition(this).X - _dragStart.X;
        if (Math.Abs(dx) > 40 && _media.HasTrack && !_expanded && !_menuOpen)
        {
            bool next = Settings.InvertMediaGesture ? dx > 0 : dx < 0;
            if (next) _media.Next();
            else _media.Previous();
            UpdateMode();
            return;
        }
        if (Math.Abs(dx) < 8)
        {
            if (_menuOpen) _menuOpen = false;
            else _expanded = !_expanded;
            UpdateMode();
        }
    }

    void Pill_PointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (_media.HasTrack && !_expanded)
        {
            _media.SwitchPlayer(e.Delta.Y > 0 ? -1 : 1);
        }
        else
        {
            LinuxAudioService.AdjustVolume(e.Delta.Y > 0 ? 5 : -5);
        }
    }

    void SeekBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        double frac = Math.Clamp(e.GetPosition(SeekBar).X / Math.Max(SeekBar.Bounds.Width, 1), 0, 1);
        _media.Seek(frac);
    }

    void NoticeAction_Click(object? sender, RoutedEventArgs e)
    {
        _noticeAction?.Invoke();
        _noticeAction = null;
        UpdateMode();
    }

    void SideBubble_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _menuOpen = true;
        _expanded = false;
        UpdateMode();
    }

    void Play_Click(object? sender, RoutedEventArgs e) => _media.TogglePlay();
    void Next_Click(object? sender, RoutedEventArgs e) => _media.Next();
    void Prev_Click(object? sender, RoutedEventArgs e) => _media.Previous();

    void ToggleNotch_Click(object? sender, RoutedEventArgs e)
    {
        Settings.Notch = !Settings.Notch;
        Reposition();
        SyncMenuLabels();
        AdvanceAnim();
    }

    void CycleAlign_Click(object? sender, RoutedEventArgs e)
    {
        Settings.IslandAlign = (IslandAlign)(((int)Settings.IslandAlign + 1) % 3);
        Reposition();
        SyncMenuLabels();
    }

    void ToggleStats_Click(object? sender, RoutedEventArgs e)
    {
        Settings.SystemStats = !Settings.SystemStats;
        SyncMenuLabels();
    }

    void ToggleNotif_Click(object? sender, RoutedEventArgs e)
    {
        Settings.InterceptNotifications = !Settings.InterceptNotifications;
        SyncMenuLabels();
    }

    async void CheckUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (_updater.State == Updater.Stage.Available)
        {
            if (await _updater.InstallAsync()) Close();
        }
        else
        {
            await _updater.CheckAsync(true);
        }
    }

    void Exit_Click(object? sender, RoutedEventArgs e) => Close();

    void SyncMenuLabels()
    {
        MenuShapeBtn.Content = "Форма: " + (Settings.Notch ? "Чёлка" : "Пилюля");
        MenuAlignBtn.Content = "Выравнивание: " + Settings.IslandAlign switch
        {
            IslandAlign.Left => "Слева",
            IslandAlign.Right => "Справа",
            _ => "Центр"
        };
        MenuStatsBtn.Content = "Мониторинг CPU/RAM: " + (Settings.SystemStats ? "Вкл" : "Выкл");
        MenuNotifBtn.Content = "Уведомления Linux: " + (Settings.InterceptNotifications ? "Вкл" : "Выкл");
    }
}
