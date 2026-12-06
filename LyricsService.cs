using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DynamicIsland;

sealed partial class LyricsService
{
    public readonly record struct Line(TimeSpan Time, string Text, bool Opposite = false, bool IsSubline = false, bool IsSynced = true);

    sealed record Candidate(double Duration, double End, Line[] Lines);

    delegate Task<Candidate[]> Source(string title, string artist);

    const string SearchUrl = "https://lrclib.net/api/search?";
    const string OwnAgent = "DynamicIsland/1.0";
    const string TitleSeparator = " - ";
    const double DurationTolerance = 4;
    const double EndSlack = 1;
    const double MinTimeline = 1;
    const double RestretchAfter = 0.5;
    const double MinUsualDuration = 30;
    const double MinStretch = 0.5, MaxStretch = 2;
    const int Attempts = 2;
    const int RetryDelayMs = 1500;
    const int MaxMinutes = 24 * 60;

    static readonly Line[] None = [];
    static readonly HttpClient Http = CreateClient();
    static readonly Source[] Sources = [FromLrclib, FromDeezer, FromNetEase, FromQqMusic, FromKugou, FromPaxsenix];
    const string Rework = @"remix|rmx|sped\s*up|speed\s*up|slowed|reverb|nightcore|hardstyle|phonk|bootleg|mashup|ремикс";

    static readonly Regex Noise = new(
        @"\s*[\(\[][^\)\]]*\b(official|video|audio|lyrics?|visuali[sz]er|remaster(ed)?|hd|hq|4k|mv|feat|ft|prod|edit|mix|version|cover|клип|премьера|"
        + Rework + @")\b[^\)\]]*[\)\]]",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Reworked = new(@"\b(" + Rework + @")\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex ReworkTail = new(@"\s*[-–—+]?\s*\b(" + Rework + @")\b.*$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Pipes = new(@"\s*\|[^|]*\|\s*|\s+\|\s.*$", RegexOptions.Compiled);
    static readonly Regex Channel = new(@"\s*-\s*Topic$|\s*VEVO$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    static readonly Regex Stamped = new(@"^((?:\[\d+:\d+(?:\.\d+)?\])+)(.*)$", RegexOptions.Compiled);
    static readonly Regex Stamp = new(@"\[(\d+):(\d+(?:\.\d+)?)\]", RegexOptions.Compiled);
    static readonly Regex OffsetTag = new(@"\[offset:\s*([+-]?\d+)\s*\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    Candidate[][] _found = [];
    Line[] _stretched = None;
    double _stretchedFor;
    bool _reworked;
    string _trackKey = "";
    int _requestVersion;

    public event Action? Changed;

    public bool IsPending { get; private set; }

    public void Track(string title, string artist, LyricSource sources)
    {
        string key = title + "\n" + artist + "\n" + sources;
        if (key == _trackKey) return;

        _trackKey = key;
        _found = [];
        _stretchedFor = 0;
        _reworked = Reworked.IsMatch(title);
        int version = ++_requestVersion;
        IsPending = title.Length > 0;
        if (IsPending) _ = LoadAsync(title, artist, sources, version);
    }

    public Line[] LinesFor(TimeSpan duration)
    {
        double seconds = duration.TotalSeconds;
        if (seconds < MinTimeline) return None;

        Line[] best = None;
        double bestScore = double.NegativeInfinity;
        foreach (Candidate[] source in _found)
        {
            foreach (Candidate candidate in source)
            {
                if (candidate.End > seconds + EndSlack && candidate.Lines.Any(l => l.IsSynced)) continue;
                double gap = Math.Abs(candidate.Duration - seconds);
                if (gap > 15.0) continue;
                double score = ScoreCandidate(candidate, seconds);
                if (score > bestScore)
                {
                    best = candidate.Lines;
                    bestScore = score;
                }
            }
        }
        if (best.Length > 0) return best;

        if (Math.Abs(seconds - _stretchedFor) > RestretchAfter)
        {
            _stretched = Stretch(seconds);
            _stretchedFor = seconds;
        }
        return _stretched;
    }

    static double ScoreCandidate(Candidate c, double trackSeconds)
    {
        if (c.Lines.Length == 0) return double.NegativeInfinity;
        bool synced = c.Lines.Any(l => l.IsSynced);
        bool hasOpposite = c.Lines.Any(l => l.Opposite);
        bool hasSubline = c.Lines.Any(l => l.IsSubline);
        int textLines = c.Lines.Count(l => !Lyric.IsWordless(l.Text));
        double gap = Math.Abs(c.Duration - trackSeconds);

        double score = (synced ? 1000.0 : 0.0)
            + (hasOpposite ? 120.0 : 0.0)
            + (hasSubline ? 120.0 : 0.0)
            + Math.Min(textLines, 160) * 2.0
            - gap * 10.0;
        if (gap <= DurationTolerance) score += 80.0;
        return score;
    }

    public TimeSpan UsualLength => _reworked ? TimeSpan.Zero : TimeSpan.FromSeconds(UsualCandidate()?.Duration ?? 0);

    Candidate? UsualCandidate() => _found.SelectMany(source => source).Where(c => c.Duration >= MinUsualDuration && c.End <= c.Duration + EndSlack)
        .GroupBy(c => Math.Round(c.Duration)).OrderByDescending(g => g.Count()).FirstOrDefault()?.First();

    Line[] Stretch(double seconds)
    {
        Candidate? usual = UsualCandidate();
        if (usual == null) return None;

        double ratio = seconds / usual.Duration;
        if (ratio is < MinStretch or > MaxStretch) return None;
        return Array.ConvertAll(usual.Lines, line => new Line(line.Time * ratio, line.Text));
    }

    static readonly string LyricsCacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DynamicIsland", "Cache", "Lyrics");

    static string GetCachePath(string title, string artist)
    {
        string raw = $"{artist}_{title}".ToLowerInvariant();
        char[] invalid = Path.GetInvalidFileNameChars();
        string safe = new string(raw.Select(c => invalid.Contains(c) ? '_' : c).ToArray());
        if (safe.Length > 80) safe = safe.Substring(0, 80);
        return Path.Combine(LyricsCacheDir, safe + ".json");
    }

    static int[] GetSourceRatings()
    {
        try
        {
            var parts = Settings.LyricSourceRatings.Split(',', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == Sources.Length)
                return parts.Select(int.Parse).ToArray();
        }
        catch { }
        return [10, 9, 8, 7, 6, 5];
    }

    static void AdjustRating(int rank, int delta)
    {
        try
        {
            var ratings = GetSourceRatings();
            if (rank >= 0 && rank < ratings.Length)
            {
                ratings[rank] = Math.Clamp(ratings[rank] + delta, 1, 100);
                Settings.LyricSourceRatings = string.Join(",", ratings);
            }
        }
        catch { }
    }

    async Task LoadAsync(string title, string artist, LyricSource sources, int version)
    {
        string cacheFile = GetCachePath(title, artist);
        if (File.Exists(cacheFile))
        {
            try
            {
                string json = await File.ReadAllTextAsync(cacheFile);
                var cached = JsonSerializer.Deserialize<Candidate[]>(json);
                if (cached != null && cached.Length > 0 && version == _requestVersion)
                {
                    _found = [cached];
                    _stretchedFor = 0;
                    IsPending = false;
                    Changed?.Invoke();
                    return;
                }
            }
            catch { }
        }

        var found = new Candidate[Sources.Length][];
        Array.Fill(found, []);

        var ratings = GetSourceRatings();
        var prioritized = Enumerable.Range(0, Sources.Length)
            .Where(rank => sources.HasFlag((LyricSource)(1 << rank)))
            .OrderByDescending(rank => ratings[rank])
            .ToList();

        var tasks = prioritized.Select(rank => LoadFromAsync(Sources[rank], rank, title, artist, version, found)).ToArray();
        await Task.WhenAll(tasks);
        if (version != _requestVersion) return;

        for (int i = 0; i < found.Length; i++)
        {
            if (found[i].Length > 0)
            {
                int maxLines = found[i].Max(c => c.Lines.Length);
                if (maxLines >= 20) AdjustRating(i, +1);
                else if (maxLines < 8) AdjustRating(i, -1);
            }
        }

        if (_found.Length > 0 && _found.Any(s => s.Length > 0))
        {
            try
            {
                Directory.CreateDirectory(LyricsCacheDir);
                var allCandidates = _found.SelectMany(s => s).ToArray();
                if (allCandidates.Length > 0)
                {
                    string json = JsonSerializer.Serialize(allCandidates);
                    await File.WriteAllTextAsync(cacheFile, json);
                }
            }
            catch { }
        }

        IsPending = false;
        Changed?.Invoke();
    }

    async Task LoadFromAsync(Source source, int rank, string title, string artist, int version, Candidate[][] found)
    {
        try { found[rank] = await Task.Run(() => source(title, artist)); }
        catch { }
        if (version != _requestVersion || found[rank].Length == 0) return;

        _found = found;
        _stretchedFor = 0;
        Changed?.Invoke();
    }

    static async Task<Candidate[]> FromLrclib(string title, string artist)
    {
        foreach (string query in Queries(title, artist))
        {
            using JsonDocument? json = await AskAsync(SearchUrl + query);
            if (json == null || json.RootElement.ValueKind != JsonValueKind.Array) continue;

            Candidate[] found = json.RootElement.EnumerateArray().Select(ToCandidate).OfType<Candidate>().ToArray();
            if (found.Length > 0) return found;
        }
        return [];
    }

    static Candidate? ToCandidate(JsonElement item)
    {
        if (!item.TryGetProperty("duration", out JsonElement duration) || duration.ValueKind != JsonValueKind.Number) return null;
        double dur = duration.GetDouble();
        if (item.TryGetProperty("syncedLyrics", out JsonElement synced) && synced.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(synced.GetString()))
        {
            return Timed(synced.GetString()!, dur);
        }
        if (item.TryGetProperty("plainLyrics", out JsonElement plain) && plain.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(plain.GetString()))
        {
            return Unsynced(plain.GetString()!, dur);
        }
        return null;
    }

    static Candidate? Unsynced(string plain, double duration)
    {
        var raw = plain.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToArray();
        if (raw.Length == 0 || duration <= 4) return null;
        double usable = Math.Max(duration - 6.0, 2.0);
        double step = usable / raw.Length;
        var lines = new Line[raw.Length];
        for (int i = 0; i < raw.Length; i++)
        {
            lines[i] = new Line(TimeSpan.FromSeconds(3.0 + i * step), raw[i], IsSynced: false);
        }
        return new Candidate(duration, duration - 2.0, lines);
    }

    static Candidate? Timed(string lrc, double duration)
    {
        Line[] lines = Parse(lrc);
        if (lines.Length == 0) return null;
        double end = lines.LastOrDefault(line => line.Text.Length > 0).Time.TotalSeconds;
        return new Candidate(duration, end, lines);
    }

    static async Task<JsonDocument?> AskAsync(string url, string? site = null, string? pass = null, string? body = null)
    {
        for (int attempt = 0; attempt < Attempts; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(body == null ? HttpMethod.Get : HttpMethod.Post, url);
                if (body != null) request.Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
                if (pass != null) request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", pass);
                if (site != null)
                {
                    request.Headers.Referrer = new Uri(site);
                    request.Headers.UserAgent.ParseAdd(Browser);
                }
                else
                {
                    request.Headers.UserAgent.ParseAdd(OwnAgent);
                }
                using HttpResponseMessage response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
                response.EnsureSuccessStatusCode();
                using var stream = await response.Content.ReadAsStreamAsync();
                return await JsonDocument.ParseAsync(stream);
            }
            catch (HttpRequestException)
            {
                if (attempt + 1 < Attempts) await Task.Delay(RetryDelayMs);
            }
            catch (Exception ex) when (ex is TaskCanceledException or JsonException)
            {
                return null;
            }
        }
        return null;
    }

    static IEnumerable<string> Queries(string title, string artist)
    {
        (string song, string by) = Cleaned(title, artist);

        if (by.Length > 0) yield return $"track_name={Uri.EscapeDataString(song)}&artist_name={Uri.EscapeDataString(by)}";

        int dash = song.IndexOf(TitleSeparator, StringComparison.Ordinal);
        if (dash > 0)
        {
            yield return $"track_name={Uri.EscapeDataString(song[(dash + TitleSeparator.Length)..])}&artist_name={Uri.EscapeDataString(song[..dash])}";
            yield return "q=" + Uri.EscapeDataString(song.Replace(TitleSeparator, " "));
        }
        else
        {
            yield return "q=" + Uri.EscapeDataString(by.Length > 0 ? by + " " + song : song);
        }
    }

    static (string Song, string By) Cleaned(string title, string artist)
    {
        string song = ReworkTail.Replace(Pipes.Replace(Noise.Replace(title, ""), " "), "").Replace('—', '-').Replace('–', '-').Trim();
        return (song.Length == 0 ? title : song, Channel.Replace(artist, "").Trim());
    }

    static Line[] Parse(string lrc)
    {
        var lines = new List<Line>();
        double offsetSec = 0;
        foreach (string raw in lrc.Split('\n'))
        {
            string trimmed = raw.Trim();
            Match offsetMatch = OffsetTag.Match(trimmed);
            if (offsetMatch.Success && double.TryParse(offsetMatch.Groups[1].Value, NumberStyles.Integer | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out double offsetMs))
            {
                offsetSec = offsetMs / 1000.0;
                continue;
            }

            Match stamped = Stamped.Match(trimmed);
            if (!stamped.Success) continue;

            string text = stamped.Groups[2].Value.Trim();
            bool opposite = false, isSubline = false;
            if (text.StartsWith("v2:", StringComparison.OrdinalIgnoreCase) || text.StartsWith("[v2]", StringComparison.OrdinalIgnoreCase))
            {
                opposite = true;
                text = text[(text.StartsWith("[") ? 4 : 3)..].Trim();
            }
            else if (text.StartsWith("v1:", StringComparison.OrdinalIgnoreCase) || text.StartsWith("[v1]", StringComparison.OrdinalIgnoreCase))
            {
                text = text[(text.StartsWith("[") ? 4 : 3)..].Trim();
            }
            if (text.StartsWith("bg:", StringComparison.OrdinalIgnoreCase) || text.StartsWith("[bg]", StringComparison.OrdinalIgnoreCase))
            {
                isSubline = true;
                text = text[(text.StartsWith("[") ? 4 : 3)..].Trim();
            }
            else if (text.Length >= 2 && text[0] == '(' && text[^1] == ')' && !Lyric.IsWordless(text))
            {
                isSubline = true;
                text = text[1..^1].Trim();
            }

            foreach (Match stamp in Stamp.Matches(stamped.Groups[1].Value))
            {
                if (!int.TryParse(stamp.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int minutes)
                    || !double.TryParse(stamp.Groups[2].Value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double rest)
                    || minutes > MaxMinutes) continue;
                double totalSec = Math.Max(0, minutes * 60 + rest + offsetSec);
                lines.Add(new Line(TimeSpan.FromSeconds(totalSec), text, opposite, isSubline, true));
            }
        }
        return InsertBreakDots(lines.OrderBy(line => line.Time).ToArray());
    }

    static Line[] InsertBreakDots(Line[] sorted)
    {
        if (sorted.Length == 0) return sorted;
        var result = new List<Line>(sorted.Length + 4);
        if (sorted[0].Time.TotalSeconds >= 4.5 && !Lyric.IsWordless(sorted[0].Text))
        {
            result.Add(new Line(TimeSpan.FromSeconds(0.5), "...", IsSynced: true));
        }
        for (int i = 0; i < sorted.Length; i++)
        {
            result.Add(sorted[i]);
            if (i + 1 < sorted.Length)
            {
                double gap = (sorted[i + 1].Time - sorted[i].Time).TotalSeconds;
                if (gap >= 5.0 && !Lyric.IsWordless(sorted[i].Text) && !Lyric.IsWordless(sorted[i + 1].Text))
                {
                    result.Add(new Line(sorted[i].Time + TimeSpan.FromSeconds(2.5), "...", sorted[i].Opposite, false, true));
                }
            }
        }
        return result.ToArray();
    }

    static HttpClient CreateClient()
    {
        return new HttpClient(new HttpClientHandler { AutomaticDecompression = System.Net.DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(15) };
    }
}
