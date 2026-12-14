using System.Runtime.CompilerServices;
using DeskContainer.Core.DynamicIsland;
using DeskContainer.Windows.DynamicIsland;

namespace DeskContainer.App.Components.NotificationForward;

internal sealed class NotificationForwardComponent : IDynamicIslandComponent
{
    private const string DismissAction = "toast.dismiss";
    private const string ToggleBodyAction = "toast.toggleBody";

    public static readonly DynamicIslandComponentDescriptor ComponentDescriptor = new(
        Id: "notifications.windows",
        DisplayName: "系统通知转发",
        Description: "监听 Windows 通知中心新通知并以 Fluent Flyout 弹出，全屏时自动收入静音摘要队列",
        Category: DynamicIslandComponentCategory.TransientNotification,
        DefaultPriority: 80,
        Capabilities: DynamicIslandComponentCapabilities.ExpandedView
            | DynamicIslandComponentCapabilities.TransientPopup
            | DynamicIslandComponentCapabilities.FullscreenSilentQueue);

    private readonly WindowsNotificationAdapter _adapter = new();
    private IDynamicIslandComponentHost? _host;
    private WindowsNotificationItem? _latest;
    private bool _bodyExpanded;
    private bool _active;

    [ModuleInitializer]
    internal static void Register()
    {
        DynamicIslandComponentRegistry.Default.Register(ComponentDescriptor, static () => new NotificationForwardComponent());
    }

    public DynamicIslandComponentDescriptor Descriptor => ComponentDescriptor;
    public DynamicIslandComponentHealth Health { get; private set; } = DynamicIslandComponentHealth.Uninitialized;
    public string? HealthReason { get; private set; }

    public async ValueTask<ComponentInitResult> InitializeAsync(IDynamicIslandComponentHost host, CancellationToken cancellationToken)
    {
        _host = host;
        var (ready, reason) = await _adapter.InitializeAsync(cancellationToken).ConfigureAwait(false);
        Health = ready ? DynamicIslandComponentHealth.Ready : DynamicIslandComponentHealth.Unavailable;
        HealthReason = reason;
        return new ComponentInitResult(Health, reason);
    }

    public ValueTask ActivateAsync(CancellationToken cancellationToken)
    {
        if (_active) return ValueTask.CompletedTask;
        _active = true;
        _adapter.NotificationReceived += OnNotificationReceived;
        return ValueTask.CompletedTask;
    }

    public ValueTask DeactivateAsync(CancellationToken cancellationToken)
    {
        _active = false;
        _adapter.NotificationReceived -= OnNotificationReceived;
        _latest = null;
        return ValueTask.CompletedTask;
    }

    public IslandCompactPresentation? BuildCompactPresentation() => null;

    public IslandExpandedPresentation? BuildExpandedPresentation()
    {
        if (_latest is not { } item)
        {
            return null;
        }

        return new IslandExpandedPresentation(
            WidthDip: _bodyExpanded ? 410 : 378,
            HeightDip: _bodyExpanded ? 132 : 112,
            Title: item.Title,
            HeaderAppName: item.AppName,
            HeaderTimestamp: "刚刚",
            BodyText: string.IsNullOrWhiteSpace(item.Body) ? "新系统通知" : item.Body,
            BodyExpanded: _bodyExpanded,
            Graphic: new IslandVisualGraphic(IslandGraphicKind.Notification, 0xFF0078D4u),
            CanCollapse: false,
            FooterHint: "悬停暂停 · 点击展开 · Alt 点穿",
            Actions: new IslandActionButton[]
            {
                new(ToggleBodyAction, _bodyExpanded ? "收起" : "展开", Style: IslandActionStyle.Standard),
                new(DismissAction, "清除", Style: IslandActionStyle.Accent),
            });
    }

    public ValueTask HandleInteractionAsync(IslandInteraction interaction, CancellationToken cancellationToken)
    {
        if (interaction.Kind == IslandInteractionKind.ToggleExpand ||
            (interaction.Kind == IslandInteractionKind.ClickAction && interaction.TargetId == ToggleBodyAction))
        {
            _bodyExpanded = !_bodyExpanded;
            _host?.ReportStateChanged(new DynamicIslandComponentStateUpdate(
                IsActive: false,
                Expanded: BuildExpandedPresentation()));
            return ValueTask.CompletedTask;
        }

        if (interaction.Kind == IslandInteractionKind.ClickAction && interaction.TargetId == DismissAction)
        {
            if (_latest is { } item)
            {
                _adapter.RemoveNotification(item.NotificationId);
            }

            _latest = null;
            _bodyExpanded = false;
            _host?.ReportStateChanged(new DynamicIslandComponentStateUpdate(
                IsActive: false,
                DismissTransient: true));
        }

        return ValueTask.CompletedTask;
    }

    private void OnNotificationReceived(WindowsNotificationItem item)
    {
        if (!_active) return;
        _latest = item;
        _bodyExpanded = false;

        var silent = new DynamicIslandSilentNotification(
            Id: item.NotificationId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            AppName: item.AppName,
            Title: item.Title,
            Body: item.Body,
            Timestamp: item.Timestamp,
            SourceComponentId: ComponentDescriptor.Id);

        _host?.ReportStateChanged(new DynamicIslandComponentStateUpdate(
            IsActive: false,
            Expanded: BuildExpandedPresentation(),
            TransientRequest: new DynamicIslandTransientRequest(
                DurationMs: 5000,
                HoverPausesTimer: true,
                CanExpandOnClick: true,
                GhostClickThrough: false),
            SilentNotification: silent));
    }

    public async ValueTask DisposeAsync()
    {
        await DeactivateAsync(CancellationToken.None).ConfigureAwait(false);
        await _adapter.DisposeAsync().ConfigureAwait(false);
        Health = DynamicIslandComponentHealth.Disposed;
    }
}
