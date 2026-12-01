using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace DynamicIsland;

sealed class LinuxMediaService
{
    public sealed record PlayerSession(string Id, string Name, bool IsPlaying, bool IsActive);

    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(5) };

    readonly DispatcherTimer _poll = new() { Interval = TimeSpan.FromMilliseconds(500) };
    string? _pinnedPlayer;
    string _activePlayer = "";
    string _lastArtUrl = "";
    string _lastTrackKey = "";
    DateTime _positionAt = DateTime.UtcNow;

    public event Action? Changed;

    public string Title { get; private set; } = "";
    public string Artist { get; private set; } = "";
    public string SourceName { get; private set; } = "";
    public bool IsPlaying { get; private set; }
    public bool HasTrack => Title.Length > 0;
    public TimeSpan Position { get; private set; }
    public TimeSpan Duration { get; private set; }
    public Bitmap? Art { get; private set; }
    public List<PlayerSession> Sessions { get; private set; } = [];

    public TimeSpan LivePosition
    {
        get
        {
            if (!IsPlaying) return Position;
            var pos = Position + (DateTime.UtcNow - _positionAt);
            return Duration > TimeSpan.Zero && pos > Duration ? Duration : pos;
        }
    }

    public void Start()
    {
        _poll.Tick += async (_, _) => await RefreshAsync();
        _poll.Start();
        _ = RefreshAsync();
    }

    public void TogglePlay() => RunPlayerctl("play-pause", _activePlayer);
    public void Next() => RunPlayerctl("next", _activePlayer);
    public void Previous() => RunPlayerctl("previous", _activePlayer);
    public void Seek(double fraction)
    {
        if (Duration <= TimeSpan.Zero) return;
        double sec = Math.Clamp(fraction, 0, 1) * Duration.TotalSeconds;
        RunPlayerctl($"position {sec.ToString("F1", CultureInfo.InvariantCulture)}", _activePlayer);
    }

    public void ActivatePlayer(string playerId)
    {
        _pinnedPlayer = playerId;
        _ = RefreshAsync();
    }

    public void TogglePlayer(string playerId)
    {
        RunPlayerctl("play-pause", playerId);
        _ = RefreshAsync();
    }

    public void SwitchPlayer(int direction)
    {
        if (Sessions.Count < 2) return;
        int idx = Sessions.FindIndex(s => s.Id == _activePlayer);
        int next = idx < 0 ? 0 : ((idx + direction) % Sessions.Count + Sessions.Count) % Sessions.Count;
        _pinnedPlayer = Sessions[next].Id;
        _ = RefreshAsync();
    }

    async Task RefreshAsync()
    {
        try
        {
            string rawPlayers = await RunCaptureAsync("playerctl", "-l");
            var playerIds = rawPlayers.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

            if (playerIds.Count == 0)
            {
                if (HasTrack || Sessions.Count > 0)
                {
                    Sessions = [];
                    _activePlayer = "";
                    Title = Artist = SourceName = "";
                    IsPlaying = false;
                    Art = null;
                    Changed?.Invoke();
                }
                return;
            }

            var list = new List<PlayerSession>();
            string? playingId = null;
            foreach (var id in playerIds)
            {
                string st = (await RunCaptureAsync("playerctl", $"-p {id} status")).Trim();
                bool playing = string.Equals(st, "Playing", StringComparison.OrdinalIgnoreCase);
                if (playing && playingId == null) playingId = id;
                list.Add(new PlayerSession(id, FriendlyName(id), playing, false));
            }

            string target = _pinnedPlayer != null && playerIds.Contains(_pinnedPlayer)
                ? _pinnedPlayer
                : (playingId ?? playerIds[0]);

            _activePlayer = target;
            Sessions = list.Select(s => s with { IsActive = s.Id == target }).ToList();
            SourceName = FriendlyName(target);

            string meta = await RunCaptureAsync("playerctl", $"-p {target} metadata --format \"{{{{status}}}}|{{{{title}}}}|{{{{artist}}}}|{{{{mpris:length}}}}|{{{{position}}}}|{{{{mpris:artUrl}}}}\"");
            var parts = meta.Split('|');
            if (parts.Length >= 6)
            {
                bool playing = string.Equals(parts[0].Trim(), "Playing", StringComparison.OrdinalIgnoreCase);
                string title = parts[1].Trim();
                string artist = parts[2].Trim();
                long.TryParse(parts[3].Trim(), out long lenUs);
                long.TryParse(parts[4].Trim(), out long posUs);
                string artUrl = parts[5].Trim();

                IsPlaying = playing;
                Title = title;
                Artist = artist;
                Duration = TimeSpan.FromMicroseconds(lenUs);
                Position = TimeSpan.FromMicroseconds(posUs);
                _positionAt = DateTime.UtcNow;

                string key = $"{target}|{title}|{artist}";
                if (artUrl != _lastArtUrl)
                {
                    _lastArtUrl = artUrl;
                    Art = await LoadArtAsync(artUrl);
                }
                if (key != _lastTrackKey) _lastTrackKey = key;
            }

            Changed?.Invoke();
        }
        catch { }
    }

    static string FriendlyName(string id)
    {
        string lower = id.Split('.')[0].ToLowerInvariant();
        return lower switch
        {
            "spotify" => "Spotify",
            "chromium" or "chrome" => "Chrome",
            "firefox" => "Firefox",
            "vlc" => "VLC",
            "mpv" => "mpv",
            "telegramdesktop" => "Telegram",
            "rhythmbox" => "Rhythmbox",
            _ => char.ToUpperInvariant(lower[0]) + lower[1..],
        };
    }

    static async Task<Bitmap?> LoadArtAsync(string url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        try
        {
            if (url.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                string path = Uri.UnescapeDataString(new Uri(url).LocalPath);
                if (File.Exists(path))
                {
                    await using var fs = File.OpenRead(path);
                    return new Bitmap(fs);
                }
            }
            else if (url.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                byte[] bytes = await Http.GetByteArrayAsync(url);
                using var ms = new MemoryStream(bytes);
                return new Bitmap(ms);
            }
        }
        catch { }
        return null;
    }

    static void RunPlayerctl(string args, string player)
    {
        try
        {
            string full = string.IsNullOrEmpty(player) ? args : $"-p {player} {args}";
            Process.Start(new ProcessStartInfo("playerctl", full) { UseShellExecute = false, CreateNoWindow = true })?.Dispose();
        }
        catch { }
    }

    static async Task<string> RunCaptureAsync(string file, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (p == null) return "";
            string output = await p.StandardOutput.ReadToEndAsync();
            await p.WaitForExitAsync();
            return output;
        }
        catch { return ""; }
    }
}
