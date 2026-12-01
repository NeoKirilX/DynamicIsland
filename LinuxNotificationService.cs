using System.Diagnostics;
using System.Text.RegularExpressions;
using Avalonia.Threading;

namespace DynamicIsland;

sealed class LinuxNotificationService
{
    readonly Action<string, string> _onNotification;
    CancellationTokenSource? _cts;

    public LinuxNotificationService(Action<string, string> onNotification) => _onNotification = onNotification;

    public void Start()
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        _ = ListenAsync(_cts.Token);
    }

    public void Stop() => _cts?.Cancel();

    async Task ListenAsync(CancellationToken token)
    {
        try
        {
            using var proc = Process.Start(new ProcessStartInfo("dbus-monitor", "--session \"interface='org.freedesktop.Notifications',member='Notify'\"")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
            if (proc == null) return;

            var strings = new List<string>();
            bool inCall = false;
            while (!token.IsCancellationRequested)
            {
                string? line = await proc.StandardOutput.ReadLineAsync(token);
                if (line == null) break;

                if (line.Contains("member=Notify"))
                {
                    inCall = true;
                    strings.Clear();
                    continue;
                }
                if (!inCall) continue;

                var m = Regex.Match(line, @"^\s*string ""(.*)""$");
                if (m.Success)
                {
                    strings.Add(m.Groups[1].Value);
                    if (strings.Count >= 5)
                    {
                        string app = strings[0];
                        string summary = strings[3];
                        string body = strings[4];
                        inCall = false;
                        string title = string.IsNullOrWhiteSpace(summary) ? app : summary;
                        if (Settings.InterceptNotifications && (!string.IsNullOrWhiteSpace(title) || !string.IsNullOrWhiteSpace(body)))
                        {
                            Dispatcher.UIThread.Post(() => _onNotification(title, body));
                        }
                    }
                }
            }
        }
        catch { }
    }
}
