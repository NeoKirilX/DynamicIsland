using System.IO;
using System.Media;
using System.Windows.Media;
using System.Windows.Threading;

namespace DynamicIsland;

sealed class Alarm
{
    const double StartVolume = 0.15;
    const double FadeSeconds = 12.0;

    MediaPlayer? _media;
    SoundPlayer? _fallback;
    DispatcherTimer? _fadeTimer;
    DateTime _startedAt;

    public void Ring(bool isAlarm = false)
    {
        Stop();
        if (!isAlarm && Settings.TimerSound == 5) return; // Mute timer sound

        try
        {
            string winMedia = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Media");
            string soundFile = isAlarm
                ? Settings.AlarmTone switch
                {
                    1 => FirstExisting(winMedia, "Alarm02.wav", "chimes.wav", "Alarm01.wav"),
                    2 => FirstExisting(winMedia, "Alarm03.wav", "Ring01.wav", "Alarm01.wav"),
                    3 => FirstExisting(winMedia, "Alarm04.wav", "tada.wav", "Alarm01.wav"),
                    _ => FirstExisting(winMedia, "Alarm01.wav", "Ring01.wav", "notify.wav"),
                }
                : Settings.TimerSound switch
                {
                    1 => FirstExisting(winMedia, "chimes.wav", "Alarm01.wav"),
                    2 => FirstExisting(winMedia, "tada.wav", "Alarm01.wav"),
                    3 => FirstExisting(winMedia, "notify.wav", "Alarm01.wav"),
                    _ => FirstExisting(winMedia, "Alarm01.wav"),
                };

            if (!File.Exists(soundFile))
            {
                SystemSounds.Exclamation.Play();
                return;
            }

            if (isAlarm)
            {
                var mp = new MediaPlayer { Volume = StartVolume };
                mp.MediaEnded += (_, _) =>
                {
                    mp.Position = TimeSpan.Zero;
                    mp.Play();
                };
                mp.Open(new Uri(soundFile, UriKind.Absolute));
                mp.Play();
                _media = mp;
                _startedAt = DateTime.UtcNow;
                _fadeTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
                _fadeTimer.Tick += (_, _) =>
                {
                    if (_media == null) return;
                    double t = Math.Clamp((DateTime.UtcNow - _startedAt).TotalSeconds / FadeSeconds, 0, 1);
                    _media.Volume = StartVolume + (1.0 - StartVolume) * t;
                    if (t >= 1) _fadeTimer?.Stop();
                };
                _fadeTimer.Start();
            }
            else
            {
                _fallback = new SoundPlayer(soundFile);
                _fallback.PlayLooping();
            }
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    static string FirstExisting(string dir, params string[] names)
    {
        foreach (string name in names)
        {
            string full = Path.Combine(dir, name);
            if (File.Exists(full)) return full;
        }
        return Path.Combine(dir, names[0]);
    }

    public void Stop()
    {
        try { _fadeTimer?.Stop(); } catch { }
        _fadeTimer = null;
        try
        {
            _media?.Stop();
            _media?.Close();
        }
        catch { }
        _media = null;
        try
        {
            _fallback?.Stop();
            _fallback?.Dispose();
        }
        catch { }
        _fallback = null;
    }
}
