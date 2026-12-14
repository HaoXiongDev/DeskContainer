namespace DeskContainer.Core.DynamicIsland;

public enum DynamicIslandComponentCategory
{
    OngoingActivity,
    TransientNotification,
    SystemStatusIndicator,
    DropZone,
}

[Flags]
public enum DynamicIslandComponentCapabilities
{
    None = 0,
    CompactView = 1 << 0,
    ExpandedView = 1 << 1,
    TransientPopup = 1 << 2,
    FullscreenSilentQueue = 1 << 3,
    DropTarget = 1 << 4,
    GhostClickThrough = 1 << 5,
}

public enum DynamicIslandComponentHealth
{
    Uninitialized,
    Ready,
    Unavailable,
    Faulted,
    Disposed,
}

public sealed record DynamicIslandComponentDescriptor(
    string Id,
    string DisplayName,
    string Description,
    DynamicIslandComponentCategory Category,
    int DefaultPriority,
    DynamicIslandComponentCapabilities Capabilities);

public sealed record ComponentInitResult(
    DynamicIslandComponentHealth Health,
    string? Reason = null)
{
    public bool IsReady => Health == DynamicIslandComponentHealth.Ready;

    public static ComponentInitResult Ready(string? reason = null) =>
        new(DynamicIslandComponentHealth.Ready, reason);

    public static ComponentInitResult Unavailable(string reason) =>
        new(DynamicIslandComponentHealth.Unavailable, reason);

    public static ComponentInitResult Faulted(string reason) =>
        new(DynamicIslandComponentHealth.Faulted, reason);
}

public sealed record DynamicIslandTransientRequest(
    int DurationMs,
    bool HoverPausesTimer = true,
    bool CanExpandOnClick = false,
    bool GhostClickThrough = false,
    int? PriorityOverride = null);

public sealed record DynamicIslandSilentNotification(
    string Id,
    string AppName,
    string Title,
    string Body,
    DateTimeOffset Timestamp,
    string? SourceComponentId = null,
    string? ActivateActionId = null);

public sealed record DynamicIslandComponentStateUpdate(
    bool IsActive,
    int? PriorityOverride = null,
    IslandCompactPresentation? Compact = null,
    IslandExpandedPresentation? Expanded = null,
    DynamicIslandTransientRequest? TransientRequest = null,
    bool DismissTransient = false,
    DynamicIslandSilentNotification? SilentNotification = null);

public interface IDynamicIslandComponentHost
{
    void ReportStateChanged(DynamicIslandComponentStateUpdate update);
    void ReportHealthChanged(DynamicIslandComponentHealth health, string? reason = null);
    void Log(string level, string message, Exception? exception = null);
}

public interface IDynamicIslandComponent : IAsyncDisposable
{
    DynamicIslandComponentDescriptor Descriptor { get; }
    DynamicIslandComponentHealth Health { get; }
    string? HealthReason { get; }

    ValueTask<ComponentInitResult> InitializeAsync(IDynamicIslandComponentHost host, CancellationToken cancellationToken);
    ValueTask ActivateAsync(CancellationToken cancellationToken);
    ValueTask DeactivateAsync(CancellationToken cancellationToken);

    IslandCompactPresentation? BuildCompactPresentation();
    IslandExpandedPresentation? BuildExpandedPresentation();
    ValueTask HandleInteractionAsync(IslandInteraction interaction, CancellationToken cancellationToken);
}

public interface IDynamicIslandDropReceiver
{
    bool CanAcceptFiles(IReadOnlyList<string> paths);
    IslandDropPrompt GetDragOverPrompt(IReadOnlyList<string> paths);
    ValueTask HandleFilesDroppedAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken);
}
