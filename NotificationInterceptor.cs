using System.Collections.Generic;
using System.Threading;
using System.Windows.Threading;
using Windows.Foundation.Metadata;
using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace DynamicIsland;

sealed class NotificationInterceptor
{
    readonly Dispatcher _dispatcher;
    readonly Action<string, string> _onNotification;
    readonly HashSet<uint> _seenIds = [];
    UserNotificationListener? _listener;
    CancellationTokenSource? _pollCts;
    bool _initialScanDone;

    public NotificationInterceptor(Dispatcher dispatcher, Action<string, string> onNotification)
    {
        _dispatcher = dispatcher;
        _onNotification = onNotification;
    }

    public async Task StartAsync()
    {
        try
        {
            if (!ApiInformation.IsTypePresent("Windows.UI.Notifications.Management.UserNotificationListener"))
                return;

            _listener = UserNotificationListener.Current;
            var status = await _listener.RequestAccessAsync();
            if (status != UserNotificationListenerAccessStatus.Allowed)
                return;

            // Try event subscription (supported in packaged / some Windows environments)
            try
            {
                _listener.NotificationChanged += Listener_NotificationChanged;
            }
            catch
            {
                // Unpackaged Win32 apps throw 0x80070490 on event subscription.
                // We fallback to polling GetNotificationsAsync below.
            }

            // Start polling loop as guaranteed notification source for unpackaged Win32
            _pollCts?.Cancel();
            _pollCts = new CancellationTokenSource();
            _ = PollLoopAsync(_pollCts.Token);
        }
        catch (Exception ex)
        {
            App.Log(ex);
        }
    }

    public void Stop()
    {
        _pollCts?.Cancel();
        _pollCts = null;
    }

    async Task PollLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (_listener != null)
                {
                    var notifs = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
                    var currentIds = new HashSet<uint>();

                    foreach (var notif in notifs)
                    {
                        uint id = notif.Id;
                        currentIds.Add(id);

                        if (!_initialScanDone)
                        {
                            _seenIds.Add(id);
                            continue;
                        }

                        if (_seenIds.Add(id))
                        {
                            ProcessNotification(notif);
                        }
                    }

                    _initialScanDone = true;
                    // Clean up dismissed IDs to prevent memory growth
                    _seenIds.RemoveWhere(id => !currentIds.Contains(id));
                }
            }
            catch { }

            try
            {
                await Task.Delay(400, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    void Listener_NotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        try
        {
            if (args.ChangeKind != UserNotificationChangedKind.Added) return;
            var notif = sender.GetNotification(args.UserNotificationId);
            if (notif != null && _seenIds.Add(notif.Id))
            {
                ProcessNotification(notif);
            }
        }
        catch { }
    }

    void ProcessNotification(UserNotification notif)
    {
        try
        {
            string app = notif.AppInfo?.DisplayInfo?.DisplayName ?? "";
            string title = "", body = "";
            var visual = notif.Notification?.Visual;
            if (visual != null)
            {
                var binding = visual.GetBinding(KnownNotificationBindings.ToastGeneric);
                if (binding != null)
                {
                    var texts = binding.GetTextElements();
                    if (texts.Count > 0) title = texts[0].Text;
                    if (texts.Count > 1) body = texts[1].Text;
                }
                if (string.IsNullOrEmpty(title) && visual.Bindings != null)
                {
                    foreach (var b in visual.Bindings)
                    {
                        var texts = b.GetTextElements();
                        if (texts.Count > 0 && string.IsNullOrEmpty(title)) title = texts[0].Text;
                        if (texts.Count > 1 && string.IsNullOrEmpty(body)) body = texts[1].Text;
                    }
                }
            }

            if (string.IsNullOrEmpty(title)) title = app;
            if (string.IsNullOrEmpty(body) && !string.IsNullOrEmpty(app) && title != app) body = app;

            if (title.Length > 0 || body.Length > 0)
            {
                _dispatcher.InvokeAsync(() => _onNotification(title, body));
            }
        }
        catch { }
    }
}
