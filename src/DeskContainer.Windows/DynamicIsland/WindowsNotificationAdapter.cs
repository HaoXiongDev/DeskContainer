using Windows.UI.Notifications;
using Windows.UI.Notifications.Management;

namespace DeskContainer.Windows.DynamicIsland;

public sealed record WindowsNotificationItem(
    uint NotificationId,
    string AppName,
    string Title,
    string Body,
    DateTimeOffset Timestamp);

public sealed class WindowsNotificationAdapter : IAsyncDisposable
{
    private UserNotificationListener? _listener;
    private readonly HashSet<uint> _seenIds = [];
    private bool _disposed;

    public event Action<WindowsNotificationItem>? NotificationReceived;

    public async ValueTask<(bool Ready, string? Reason)> InitializeAsync(CancellationToken cancellationToken)
    {
        try
        {
            _listener = UserNotificationListener.Current;
            if (_listener is null)
            {
                return (false, "系统未提供 UserNotificationListener 服务。");
            }

            var access = await _listener.RequestAccessAsync();
            if (access != UserNotificationListenerAccessStatus.Allowed)
            {
                string detail = access switch
                {
                    UserNotificationListenerAccessStatus.Denied => "Windows 通知访问权限被拒绝（请在 系统设置 -> 隐私和安全性 -> 通知 中授权）。",
                    _ => "当前为便携无包标识模式或系统尚未授予通知监听权限，已自动降级。",
                };
                _listener = null;
                return (false, detail);
            }

            var existing = await _listener.GetNotificationsAsync(NotificationKinds.Toast);
            foreach (var item in existing)
            {
                _seenIds.Add(item.Id);
            }

            _listener.NotificationChanged += OnNotificationChanged;
            return (true, null);
        }
        catch (Exception error)
        {
            _listener = null;
            return (false, $"通知监听不可用（便携无包标识进程受系统限制）：{error.Message}");
        }
    }

    public void RemoveNotification(uint notificationId)
    {
        try
        {
            _listener?.RemoveNotification(notificationId);
        }
        catch
        {
            // Ignore transient notification removal errors.
        }
    }

    private void OnNotificationChanged(UserNotificationListener sender, UserNotificationChangedEventArgs args)
    {
        if (_disposed || args.ChangeKind != UserNotificationChangedKind.Added)
        {
            return;
        }

        try
        {
            var notification = sender.GetNotification(args.UserNotificationId);
            if (notification is null || !_seenIds.Add(notification.Id))
            {
                return;
            }

            string appName = notification.AppInfo?.DisplayInfo?.DisplayName ?? "Windows 通知";
            var binding = notification.Notification?.Visual?.GetBinding(KnownNotificationBindings.ToastGeneric);
            var texts = binding?.GetTextElements().Select(e => e.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToArray() ?? [];
            string title = texts.Length > 0 ? texts[0] : appName;
            string body = texts.Length > 1 ? string.Join(" ", texts.Skip(1)) : "";

            NotificationReceived?.Invoke(new WindowsNotificationItem(
                notification.Id,
                appName,
                title,
                body,
                notification.CreationTime));
        }
        catch
        {
            // Swallow transient WinRT notification read exceptions.
        }
    }

    public ValueTask DisposeAsync()
    {
        if (_disposed) return ValueTask.CompletedTask;
        _disposed = true;
        if (_listener is not null)
        {
            _listener.NotificationChanged -= OnNotificationChanged;
            _listener = null;
        }

        return ValueTask.CompletedTask;
    }
}
