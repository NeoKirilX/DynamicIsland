using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using static DynamicIsland.Motion;

namespace DynamicIsland;

public partial class MainWindow
{
    const int MaxMinutes = 99;
    const int UrgentSeconds = 10;
    const double BellPivotY = -8;
    const double PausedOpacity = 0.5;
    const double RingNoticeSeconds = 12;
    static readonly TimeSpan RingPeriod = TimeSpan.FromSeconds(1.5);
    static readonly TimeSpan RingSwingTime = TimeSpan.FromSeconds(0.8);

    static readonly SolidColorBrush StopwatchBlue = Shades.Frozen(new SolidColorBrush(Color.FromRgb(10, 132, 255)));

    readonly Countdown _countdown = new();
    readonly Alarm _alarm = new();
    readonly System.Diagnostics.Stopwatch _stopwatch = new();
    readonly List<TimeSpan> _laps = new();
    readonly SolidColorBrush _timerTint;

    bool IsStopwatchActive => _stopwatch.IsRunning || _stopwatch.Elapsed > TimeSpan.Zero;
    bool _swPauseIconShown = true;
    readonly ScaleTransform _ringPulse = new(1, 1), _bigTimerPulse = new(1, 1);
    bool _ringing, _urgent;
    bool _pauseIconShown = true;
    int _setupMinutes = 25, _shownSeconds = -1;
    int _clockMode; // 0 = Timer, 1 = Stopwatch, 2 = Alarm
    int _lapTotal;
    string _lastAlarmMinuteKey = "";
    bool _bubbleHovered, _bubblePressed;

    void ApplyTimerTint()
    {
        TimerRing.Stroke = BubbleRing.Stroke = BigRing.Stroke = _timerTint;
        TimerText.Foreground = BubbleText.Foreground = BigTimer.Foreground = BigTimerLabel.Foreground = MenuTimer.Foreground = _timerTint;
        TimerDisc.Fill = _timerTint;
        TimerPauseIcon.Fill = TimerPauseIcon.Stroke = TimerPlayIcon.Fill = TimerPlayIcon.Stroke = _timerTint;
        TimerRing.RenderTransformOrigin = BubbleRing.RenderTransformOrigin = BigRing.RenderTransformOrigin = new Point(0.5, 0.5);
        TimerRing.RenderTransform = BubbleRing.RenderTransform = BigRing.RenderTransform = _ringPulse;
        BigTimer.RenderTransformOrigin = new Point(1, 0.5);
        BigTimer.RenderTransform = _bigTimerPulse;
        ClockModeSegments.TabColors = [_orange.Color, StopwatchBlue.Color, _green.Color];
        ClockModeSegments.PositionChanged += pos =>
        {
            if (_view != View.TimerSet || _countdown.IsActive) return;
            Color[] cols = [_orange.Color, StopwatchBlue.Color, _green.Color];
            double c = Math.Clamp(pos, 0, cols.Length - 1);
            int i0 = (int)Math.Floor(c), i1 = Math.Min(i0 + 1, cols.Length - 1);
            double t = c - i0;
            _timerTint.BeginAnimation(SolidColorBrush.ColorProperty, null);
            _timerTint.Color = Color.FromRgb(
                (byte)Math.Round(cols[i0].R + (cols[i1].R - cols[i0].R) * t),
                (byte)Math.Round(cols[i0].G + (cols[i1].G - cols[i0].G) * t),
                (byte)Math.Round(cols[i0].B + (cols[i1].B - cols[i0].B) * t));
            SyncRim();
        };
    }

    void StartTimer(TimeSpan total)
    {
        _countdown.Start(total);
        _timerBubbleWidth.Target = total.TotalHours >= 1 ? 98 : TimerBubbleWidth;
        _timerBubbleWidth.Snap(_timerBubbleWidth.Target);
        BigTimerLabel.Text = "Таймер · " + DescribeDuration(total);
        _panel = Panel.None;
        SyncTimer();
        UpdateView();
        UpdateTargets();
    }

    void StopTimer()
    {
        _countdown.Stop();
        MenuTimer.Text = "";
        SetUrgent(false);
    }

    static string DescribeDuration(TimeSpan t)
    {
        if (t.TotalHours >= 1)
        {
            int h = (int)t.TotalHours;
            int m = t.Minutes;
            return m > 0 ? $"{h} ч {m} мин" : $"{h} ч";
        }
        return t.TotalSeconds >= 60 ? (int)Math.Round(t.TotalMinutes) + " мин" : (int)t.TotalSeconds + " с";
    }

    void SyncTimer()
    {
        bool running = _countdown.IsRunning;
        if (running != _pauseIconShown)
        {
            _pauseIconShown = running;
            SwapIcons(running ? TimerPlayIcon : TimerPauseIcon, running ? TimerPauseIcon : TimerPlayIcon, TimerBigView.IsVisible);
        }
        TimerText.Opacity = BubbleText.Opacity = BigTimer.Opacity = running ? 1 : PausedOpacity;
        _shownSeconds = -1;
        UpdateTimer();
    }

    static string FormatTimerSeconds(int seconds)
    {
        if (seconds >= 3600)
            return $"{seconds / 3600}:{(seconds % 3600) / 60:00}:{seconds % 60:00}";
        return $"{seconds / 60}:{seconds % 60:00}";
    }

    void UpdateTimer()
    {
        UpdateStopwatch();
        UpdateAlarm();

        if (!_countdown.IsActive) return;
        TimeSpan left = _countdown.Remaining;
        if (left <= TimeSpan.Zero)
        {
            OnTimerFinished();
            return;
        }

        double share = _countdown.RemainingShare;
        double targetW = left.TotalHours >= 1 ? 98 : TimerBubbleWidth;
        if (_timerBubbleWidth.Target != targetW)
        {
            _timerBubbleWidth.Target = targetW;
            if (_bubbleSplit.Value < BarelyVisible) _timerBubbleWidth.Snap(targetW);
        }
        TimerRing.Progress = BubbleRing.Progress = share;
        BigRing.BeginAnimation(Ring.ProgressProperty, new DoubleAnimation(share, TimerBigView.IsVisible ? TickInterval : TimeSpan.Zero));
        int seconds = (int)Math.Ceiling(left.TotalSeconds);
        if (seconds == _shownSeconds) return;
        _shownSeconds = seconds;
        TimerText.Text = BubbleText.Text = BigTimer.Text = MenuTimer.Text = FormatTimerSeconds(seconds);

        SetUrgent(seconds <= UrgentSeconds);
        if (_urgent && _countdown.IsRunning) PulseTimer();
    }

    void SetUrgent(bool on)
    {
        if (on == _urgent) return;
        _urgent = on;
        _timerTint.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation((on ? _red : _orange).Color, Ms(300)));
        SyncRim();
    }

    void PulseTimer()
    {
        Pulse(_ringPulse, 1.24);
        Pulse(_bigTimerPulse, 1.05);
    }

    static void Pulse(ScaleTransform scale, double to)
    {
        var beat = new DoubleAnimationUsingKeyFrames { Duration = Ms(460) };
        beat.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(110)),
            new CubicEase { EasingMode = EasingMode.EaseOut }));
        beat.KeyFrames.Add(new EasingDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(460)),
            new SineEase { EasingMode = EasingMode.EaseInOut }));
        scale.AnimateScale(beat);
    }

    void OnTimerFinished()
    {
        string total = DescribeDuration(_countdown.Total);

        if (Settings.TimerIntervalMode)
        {
            _countdown.Start(_countdown.Total);
            _alarm.Ring();
            Notify(Glyph.Bell, _orange, "Интервал таймера", "Новый цикл · " + total, 4, true);
            return;
        }

        StopTimer();
        _ringing = true;
        _alarm.Ring();

        Notify(Glyph.Bell, _orange, "Таймер", "Время вышло · " + total, RingNoticeSeconds, true);
        NoticeTurn.CenterY = BellPivotY;
        NoticeTurn.BeginAnimation(RotateTransform.AngleProperty, Rounds(Sway(TimeSpan.Zero, RingSwingTime, 24, -22, 17, -13, 8, -4, 0)));
        AlarmShake.BeginAnimation(TranslateTransform.XProperty, Rounds(Sway(TimeSpan.Zero, RingSwingTime * 0.7, -3.5, 3.5, -3, 3, -2, 1.5, -1, 0)));
        Body.StartFlashing(_orange.Color, RingPeriod);
        UpdateTargets();

        static DoubleAnimationUsingKeyFrames Rounds(DoubleAnimationUsingKeyFrames once)
        {
            once.Duration = RingPeriod;
            once.RepeatBehavior = RepeatBehavior.Forever;
            return once;
        }
    }

    void SilenceAlarm()
    {
        if (!_ringing) return;
        _ringing = false;
        _alarm.Stop();
        Body.StopFlashing();
        NoticeTurn.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, Ms(160)));
        var stopShake = new DoubleAnimation(0, Ms(160));
        stopShake.Completed += (_, _) =>
        {
            if (!_ringing)
            {
                AlarmShake.BeginAnimation(TranslateTransform.XProperty, null);
                AlarmShake.X = 0;
            }
        };
        AlarmShake.BeginAnimation(TranslateTransform.XProperty, stopShake);
    }

    void SetMinutes(int minutes)
    {
        _setupMinutes = Math.Clamp(minutes, 1, MaxMinutes);
        if (_setupMinutes >= 60)
        {
            int h = _setupMinutes / 60;
            int m = _setupMinutes % 60;
            SetupText.Text = $"{h}:{m:00}:00";
            SetupText.FontSize = 32;
            SetupDurationText.Text = m > 0 ? $"{h} ч {m} мин" : $"{h} ч";
            SetupDurationText.Visibility = Visibility.Visible;
        }
        else
        {
            SetupText.Text = _setupMinutes + ":00";
            SetupText.FontSize = 38;
            SetupDurationText.Text = $"{_setupMinutes} мин";
            SetupDurationText.Visibility = Visibility.Collapsed;
        }
        SyncTimerPresets();
    }

    void SyncTimerPresets()
    {
        string active = _setupMinutes.ToString();
        Brush activeBack = Shades.Frozen(new SolidColorBrush(_orange.Color.WithAlpha(0.24)));
        foreach (Button chip in TimerPresets.Children.OfType<Button>())
        {
            bool picked = chip.Tag as string == active;
            if (picked) chip.Background = activeBack;
            else chip.ClearValue(BackgroundProperty);
            chip.Foreground = picked ? _orange : Brushes.White;
            chip.FontWeight = picked ? FontWeights.SemiBold : FontWeights.Normal;
        }

        TimerIntervalText.Text = Settings.TimerIntervalMode ? "Повтор: Вкл" : "Повтор: Выкл";
        TimerIntervalText.Foreground = Settings.TimerIntervalMode ? _orange : (Brush)FindResource("Dim");
        TimerOvertimeText.Text = Settings.TimerOvertime ? "Овертайм: Вкл" : "Овертайм: Выкл";
        TimerOvertimeText.Foreground = Settings.TimerOvertime ? _orange : (Brush)FindResource("Dim");
    }

    void TimerInterval_Click(object sender, RoutedEventArgs e)
    {
        Settings.TimerIntervalMode = !Settings.TimerIntervalMode;
        SyncTimerPresets();
    }

    void TimerOvertime_Click(object sender, RoutedEventArgs e)
    {
        Settings.TimerOvertime = !Settings.TimerOvertime;
        SyncTimerPresets();
    }

    void TimerRow_Click(object sender, RoutedEventArgs e)
    {
        SyncClockMode(false);
        SyncAlarmUi();
        UpdateStopwatch();
        ShowPanel(Panel.TimerSet);
    }

    void ClockModeSegments_Changed(int index)
    {
        int next = Math.Clamp(index, 0, 2);
        if (next == _clockMode) return;
        int prev = _clockMode;
        _clockMode = next;
        if (_clockMode == 2) SyncAlarmUi();
        SyncClockMode(true, _clockMode >= prev ? 1 : -1);
    }

    void SyncClockMode(bool animate = false, int dir = 1)
    {
        ClockModeSegments.Set(_clockMode, animate);

        StackPanel[] panels = [TimerModePanel, StopwatchModePanel, AlarmModePanel];
        TranslateTransform[] slides = [TimerModeSlide, StopwatchModeSlide, AlarmModeSlide];
        for (int i = 0; i < panels.Length; i++)
        {
            bool active = i == _clockMode;
            panels[i].Visibility = active ? Visibility.Visible : Visibility.Collapsed;
            if (active && animate)
            {
                var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                panels[i].BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Ms(220)) { EasingFunction = ease });
                slides[i].BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(dir * 18, 0, Ms(240)) { EasingFunction = ease });
            }
            else if (active)
            {
                panels[i].BeginAnimation(OpacityProperty, null);
                panels[i].Opacity = 1;
                slides[i].BeginAnimation(TranslateTransform.XProperty, null);
                slides[i].X = 0;
            }
        }

        SolidColorBrush[] tabColors = [_orange, StopwatchBlue, _green];
        if (!_countdown.IsActive)
        {
            _timerTint.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(tabColors[_clockMode].Color, Ms(220)));
            SyncRim();
        }
    }

    void UpdateStopwatch()
    {
        TimeSpan e = _stopwatch.Elapsed;
        string fullText = e.TotalHours >= 1
            ? $"{(int)e.TotalHours}:{e.Minutes:00}:{e.Seconds:00}"
            : $"{e.Minutes:00}:{e.Seconds:00}.{e.Milliseconds / 100}";
        string compactText = e.TotalHours >= 1
            ? $"{(int)e.TotalHours}:{e.Minutes:00}:{e.Seconds:00}"
            : $"{e.Minutes:00}:{e.Seconds:00}";

        StopwatchText.Text = BigStopwatch.Text = fullText;
        StopwatchToggleBtn.Content = _stopwatch.IsRunning ? "Пауза" : (e > TimeSpan.Zero ? "Продолжить" : "Старт");

        if (_stopwatch.IsRunning != _swPauseIconShown)
        {
            _swPauseIconShown = _stopwatch.IsRunning;
            SwapIcons(_stopwatch.IsRunning ? StopwatchPlayIcon : StopwatchPauseIcon, _stopwatch.IsRunning ? StopwatchPauseIcon : StopwatchPlayIcon, StopwatchBigView.IsVisible);
        }

        double ringProgress = (e.TotalSeconds % 60.0) / 60.0;
        StopwatchRing.Progress = BubbleStopwatchRing.Progress = BigStopwatchRing.Progress = ringProgress;
        StopwatchCompactText.Text = BubbleStopwatchText.Text = compactText;
        StopwatchCompactText.Opacity = BubbleStopwatchText.Opacity = BigStopwatch.Opacity = _stopwatch.IsRunning ? 1 : PausedOpacity;

        if (IsStopwatchActive)
        {
            double targetW = e.TotalHours >= 1 ? 98 : StopwatchBubbleWidth;
            if (_stopwatchBubbleWidth.Target != targetW)
            {
                _stopwatchBubbleWidth.Target = targetW;
                if (_bubbleSplit.Value < BarelyVisible) _stopwatchBubbleWidth.Snap(targetW);
            }
        }

        if (!_countdown.IsActive)
        {
            if (IsStopwatchActive) MenuTimer.Text = compactText;
            else MenuTimer.Text = Settings.AlarmEnabled ? $"{Settings.AlarmHour:00}:{Settings.AlarmMinute:00}" : "";
        }
    }

    void StopwatchToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_stopwatch.IsRunning) _stopwatch.Stop();
        else _stopwatch.Start();
        UpdateStopwatch();
        UpdateView();
        UpdateTargets();
    }

    void StopwatchLap_Click(object sender, RoutedEventArgs e)
    {
        if (_stopwatch.Elapsed <= TimeSpan.Zero) return;
        _lapTotal++;
        _laps.Insert(0, _stopwatch.Elapsed);
        if (_laps.Count > 3) _laps.RemoveAt(_laps.Count - 1);
        StopwatchLapsText.Text = string.Join("   ·   ", _laps.Select((t, i) => $"#{_lapTotal - i} {t.Minutes:00}:{t.Seconds:00}.{t.Milliseconds / 100}"));
        var last = _laps[0];
        BigStopwatchLapInfo.Text = $"Круг #{_lapTotal} · {last.Minutes:00}:{last.Seconds:00}.{last.Milliseconds / 100}";
        BigStopwatchLapInfo.Visibility = Visibility.Visible;
    }

    void StopwatchReset_Click(object sender, RoutedEventArgs e)
    {
        _stopwatch.Reset();
        _laps.Clear();
        _lapTotal = 0;
        StopwatchLapsText.Text = "Кругов пока нет";
        BigStopwatchLapInfo.Text = "";
        BigStopwatchLapInfo.Visibility = Visibility.Collapsed;
        UpdateStopwatch();
        UpdateView();
        UpdateTargets();
    }

    void StopwatchCancel_Click(object sender, RoutedEventArgs e)
    {
        _stopwatch.Reset();
        _laps.Clear();
        _lapTotal = 0;
        StopwatchLapsText.Text = "Кругов пока нет";
        BigStopwatchLapInfo.Text = "";
        BigStopwatchLapInfo.Visibility = Visibility.Collapsed;
        UpdateStopwatch();
        ShowPanel(Panel.None);
        UpdateTargets();
    }

    void AdjustAlarmMinutes(int delta)
    {
        int total = (Settings.AlarmHour * 60 + Settings.AlarmMinute + delta) % 1440;
        if (total < 0) total += 1440;
        Settings.AlarmHour = total / 60;
        Settings.AlarmMinute = total % 60;
        SyncAlarmUi();
    }

    void SyncAlarmUi()
    {
        AlarmText.Text = $"{Settings.AlarmHour:00}:{Settings.AlarmMinute:00}";
        AlarmStatusText.Text = Settings.AlarmEnabled ? $"Включён на {Settings.AlarmHour:00}:{Settings.AlarmMinute:00}" : "Выключен";
        AlarmStatusText.Foreground = Settings.AlarmEnabled ? _green : (Brush)FindResource("Dim");
        AlarmToggleBtn.Content = Settings.AlarmEnabled ? "Выключить будильник" : "Включить будильник";
        if (Settings.AlarmEnabled)
        {
            AlarmToggleBtn.Background = Shades.Frozen(new SolidColorBrush(_green.Color.WithAlpha(0.24)));
            AlarmToggleBtn.Foreground = _green;
        }
        else
        {
            AlarmToggleBtn.Background = _green;
            AlarmToggleBtn.Foreground = Brushes.Black;
        }
    }

    void AlarmLess_Click(object sender, RoutedEventArgs e) => AdjustAlarmMinutes(-1);
    void AlarmMore_Click(object sender, RoutedEventArgs e) => AdjustAlarmMinutes(1);
    void AlarmPreset_Click(object sender, RoutedEventArgs e) => AdjustAlarmMinutes(int.Parse((string)((Button)sender).Tag));

    void AlarmToggle_Click(object sender, RoutedEventArgs e)
    {
        Settings.AlarmEnabled = !Settings.AlarmEnabled;
        _lastAlarmMinuteKey = "";
        SyncAlarmUi();
    }

    void UpdateAlarm()
    {
        if (!Settings.AlarmEnabled || _ringing) return;
        DateTime now = DateTime.Now;
        if (now.Hour != Settings.AlarmHour || now.Minute != Settings.AlarmMinute) return;
        string key = now.ToString("yyyyMMddHHmm");
        if (key == _lastAlarmMinuteKey) return;
        _lastAlarmMinuteKey = key;
        Settings.AlarmEnabled = false;
        SyncAlarmUi();

        _ringing = true;
        _alarm.Ring();
        Notify(Glyph.Bell, _orange, "Будильник", $"{Settings.AlarmHour:00}:{Settings.AlarmMinute:00}", RingNoticeSeconds, true);
        NoticeTurn.CenterY = BellPivotY;
        var swing = Sway(TimeSpan.Zero, RingSwingTime, 24, -22, 17, -13, 8, -4, 0);
        swing.Duration = RingPeriod;
        swing.RepeatBehavior = RepeatBehavior.Forever;
        NoticeTurn.BeginAnimation(RotateTransform.AngleProperty, swing);
        var shake = Sway(TimeSpan.Zero, RingSwingTime * 0.7, -3.5, 3.5, -3, 3, -2, 1.5, -1, 0);
        shake.Duration = RingPeriod;
        shake.RepeatBehavior = RepeatBehavior.Forever;
        AlarmShake.BeginAnimation(TranslateTransform.XProperty, shake);
        Body.StartFlashing(_orange.Color, RingPeriod);
        UpdateTargets();
    }

    void TimerLess_Click(object sender, RoutedEventArgs e) => SetMinutes(_setupMinutes - 1);

    void TimerMore_Click(object sender, RoutedEventArgs e) => SetMinutes(_setupMinutes + 1);

    void TimerPreset_Click(object sender, RoutedEventArgs e) => SetMinutes(int.Parse((string)((Button)sender).Tag));

    void TimerStart_Click(object sender, RoutedEventArgs e) => StartTimer(TimeSpan.FromMinutes(_setupMinutes));

    void TimerToggle_Click(object sender, RoutedEventArgs e)
    {
        _countdown.Toggle();
        SyncTimer();
    }

    void TimerCancel_Click(object sender, RoutedEventArgs e)
    {
        StopTimer();
        ShowPanel(Panel.None);
        UpdateTargets();
    }

    Panel BubblePanelAt(double x)
    {
        var parts = new List<(double Width, Panel Panel)>();
        if (_bubbleRecord.Target > 0) parts.Add((_recordBubbleWidth.Target, Panel.Record));
        if (_bubbleTimer.Target > 0) parts.Add((_timerBubbleWidth.Target, Panel.Timer));
        if (_bubbleStopwatch.Target > 0) parts.Add((_stopwatchBubbleWidth.Target, Panel.Stopwatch));
        if (_bubbleUpdate.Target > 0) parts.Add((56, Panel.Update));
        if (_bubbleShelf.Target > 0) parts.Add((_shelfBubbleWidth.Value, Panel.Shelf));
        double end = 0;
        foreach ((double width, Panel panel) in parts.SkipLast(1))
        {
            end += width - BubbleOverlap;
            if (x < end + BubbleOverlap / 2) return panel;
        }
        return parts.Count > 0 ? parts[^1].Panel : Panel.None;
    }

    void Bubble_MouseEnter(object sender, MouseEventArgs e)
    {
        _bubbleHovered = true;
        UpdateTargets();
    }

    void Bubble_MouseLeave(object sender, MouseEventArgs e)
    {
        _bubbleHovered = _bubblePressed = false;
        UpdateTargets();
    }

    void Bubble_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        e.Handled = true;
        _bubblePressed = true;
        UpdateTargets();
    }

    void Bubble_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_bubblePressed) return;
        e.Handled = true;
        _bubblePressed = false;
        SelectPanel(BubblePanelAt(e.GetPosition(Bubble).X));
        UpdateView();
        UpdateTargets();
        _collapseTimeout.Start(LongCollapseDelay);
    }
}
