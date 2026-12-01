using System.Diagnostics;
using System.Text.RegularExpressions;

namespace DynamicIsland;

static class LinuxAudioService
{
    static string _lastSink = "";

    public static async Task<(int VolumePercent, bool Muted, string? SwitchedSink)> PollAsync()
    {
        try
        {
            string volOut = await RunAsync("pactl", "get-sink-volume @DEFAULT_SINK@");
            string muteOut = await RunAsync("pactl", "get-sink-mute @DEFAULT_SINK@");
            string sink = (await RunAsync("pactl", "get-default-sink")).Trim();

            int vol = 0;
            var m = Regex.Match(volOut, @"(\d+)%");
            if (m.Success) int.TryParse(m.Groups[1].Value, out vol);
            bool muted = muteOut.Contains("yes", StringComparison.OrdinalIgnoreCase);

            string? switched = null;
            if (!string.IsNullOrEmpty(sink) && sink != _lastSink)
            {
                if (!string.IsNullOrEmpty(_lastSink)) switched = FriendlySink(sink);
                _lastSink = sink;
            }
            return (vol, muted, switched);
        }
        catch
        {
            return (0, false, null);
        }
    }

    public static void AdjustVolume(int deltaPercent)
    {
        try
        {
            string sign = deltaPercent >= 0 ? $"+{deltaPercent}%" : $"{deltaPercent}%";
            Process.Start(new ProcessStartInfo("pactl", $"set-sink-volume @DEFAULT_SINK@ {sign}")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            })?.Dispose();
        }
        catch { }
    }

    static string FriendlySink(string sink)
    {
        string lower = sink.ToLowerInvariant();
        if (lower.Contains("bluez") || lower.Contains("headset") || lower.Contains("headphone")) return "Наушники";
        if (lower.Contains("hdmi")) return "HDMI Audio";
        return "Аудиовыход";
    }

    static async Task<string> RunAsync(string file, string args)
    {
        using var p = Process.Start(new ProcessStartInfo(file, args)
        {
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        });
        if (p == null) return "";
        string outStr = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return outStr;
    }
}
