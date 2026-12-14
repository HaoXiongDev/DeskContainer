using DeskContainer.App.DynamicIsland;
using DeskContainer.Core.DynamicIsland;
using Xunit;

namespace DeskContainer.Tests;

public sealed class DynamicIslandRegistryTests
{
    private sealed class ImmediateSyncContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) => d(state);
    }

    private sealed class FaultingInitComponent(string id) : IDynamicIslandComponent
    {
        public DynamicIslandComponentDescriptor Descriptor { get; } = new(
            id, "Faulting", "Throws on init", DynamicIslandComponentCategory.OngoingActivity, 100,
            DynamicIslandComponentCapabilities.CompactView);

        public DynamicIslandComponentHealth Health => DynamicIslandComponentHealth.Uninitialized;
        public string? HealthReason => null;

        public ValueTask<ComponentInitResult> InitializeAsync(IDynamicIslandComponentHost host, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Simulated component crash");

        public ValueTask ActivateAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DeactivateAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public IslandCompactPresentation? BuildCompactPresentation() => null;
        public IslandExpandedPresentation? BuildExpandedPresentation() => null;
        public ValueTask HandleInteractionAsync(IslandInteraction interaction, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class UnavailableComponent(string id) : IDynamicIslandComponent
    {
        public DynamicIslandComponentDescriptor Descriptor { get; } = new(
            id, "Unavailable", "Missing permission", DynamicIslandComponentCategory.TransientNotification, 90,
            DynamicIslandComponentCapabilities.TransientPopup | DynamicIslandComponentCapabilities.FullscreenSilentQueue);

        public DynamicIslandComponentHealth Health { get; private set; } = DynamicIslandComponentHealth.Uninitialized;
        public string? HealthReason { get; private set; }

        public ValueTask<ComponentInitResult> InitializeAsync(IDynamicIslandComponentHost host, CancellationToken cancellationToken)
        {
            Health = DynamicIslandComponentHealth.Unavailable;
            HealthReason = "Missing notification permission";
            return ValueTask.FromResult(ComponentInitResult.Unavailable(HealthReason));
        }

        public ValueTask ActivateAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DeactivateAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public IslandCompactPresentation? BuildCompactPresentation() => null;
        public IslandExpandedPresentation? BuildExpandedPresentation() => null;
        public ValueTask HandleInteractionAsync(IslandInteraction interaction, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class HealthyStubComponent(string id, int priority, bool supportsSilentQueue = false) : IDynamicIslandComponent
    {
        private IDynamicIslandComponentHost? _host;

        public DynamicIslandComponentDescriptor Descriptor { get; } = new(
            id, "Healthy", "Healthy stub", DynamicIslandComponentCategory.OngoingActivity, priority,
            DynamicIslandComponentCapabilities.CompactView
            | DynamicIslandComponentCapabilities.ExpandedView
            | (supportsSilentQueue ? DynamicIslandComponentCapabilities.FullscreenSilentQueue | DynamicIslandComponentCapabilities.TransientPopup : DynamicIslandComponentCapabilities.None));

        public DynamicIslandComponentHealth Health { get; private set; } = DynamicIslandComponentHealth.Uninitialized;
        public string? HealthReason => null;

        public ValueTask<ComponentInitResult> InitializeAsync(IDynamicIslandComponentHost host, CancellationToken cancellationToken)
        {
            _host = host;
            Health = DynamicIslandComponentHealth.Ready;
            return ValueTask.FromResult(ComponentInitResult.Ready());
        }

        public ValueTask ActivateAsync(CancellationToken cancellationToken)
        {
            _host?.ReportStateChanged(new DynamicIslandComponentStateUpdate(
                IsActive: true,
                Compact: BuildCompactPresentation()));
            return ValueTask.CompletedTask;
        }

        public void PushNotification(string title)
        {
            _host?.ReportStateChanged(new DynamicIslandComponentStateUpdate(
                IsActive: false,
                Expanded: new IslandExpandedPresentation(378, 112, title, BodyText: "Body"),
                TransientRequest: new DynamicIslandTransientRequest(4000),
                SilentNotification: new DynamicIslandSilentNotification("n1", "TestApp", title, "Body", DateTimeOffset.Now)));
        }

        public ValueTask DeactivateAsync(CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public IslandCompactPresentation BuildCompactPresentation() => new(220, 36, $"Stub:{Descriptor.Id}");
        public IslandExpandedPresentation? BuildExpandedPresentation() => null;
        public ValueTask HandleInteractionAsync(IslandInteraction interaction, CancellationToken cancellationToken) => ValueTask.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task EmptyRegistryRunsIdleFallbackWithoutErrors()
    {
        using var workspace = new TestWorkspace();
        var registry = new DynamicIslandComponentRegistry();
        await using var kernel = new DynamicIslandKernel(registry, new ImmediateSyncContext(), workspace.Root);

        await kernel.InitializeAsync(new DynamicIslandSettings(), "Alt + Space");

        var view = kernel.ResolveActiveView();
        Assert.Equal(IslandRenderKind.MediaCompact, view.Kind);
        var click = new IslandInteraction(IslandInteractionKind.ToggleExpand);
        await kernel.HandleInteractionAsync(click);
        Assert.Equal(IslandRenderKind.MediaExpanded, kernel.ResolveActiveView().Kind);
        await kernel.HandleInteractionAsync(click);
        Assert.Equal(IslandRenderKind.MediaCompact, kernel.ResolveActiveView().Kind);
        kernel.UpdateForegroundState(ForegroundOcclusionState.FullscreenQuiet);
        Assert.Equal(IslandRenderKind.Hidden, kernel.ResolveActiveView().Kind);
        kernel.UpdateForegroundState(ForegroundOcclusionState.DesktopSafe);
        Assert.Equal(IslandRenderKind.MediaCompact, kernel.ResolveActiveView().Kind);
        Assert.Null(view.Expanded);
        Assert.Empty(kernel.Components);
    }

    [Fact]
    public async Task FaultedAndUnavailableComponentsAreIsolatedWithoutAffectingHealthySibling()
    {
        using var workspace = new TestWorkspace();
        var registry = new DynamicIslandComponentRegistry();
        var faulty = new FaultingInitComponent("test.faulty");
        var unavailable = new UnavailableComponent("test.unavail");
        var healthy = new HealthyStubComponent("test.healthy", 40, supportsSilentQueue: true);

        registry.Register(faulty.Descriptor, () => faulty);
        registry.Register(unavailable.Descriptor, () => unavailable);
        registry.Register(healthy.Descriptor, () => healthy);

        await using var kernel = new DynamicIslandKernel(registry, new ImmediateSyncContext(), workspace.Root);
        await kernel.InitializeAsync(new DynamicIslandSettings(), "Alt + Space");

        Assert.Equal(DynamicIslandComponentHealth.Faulted, kernel.Components[0].Health);
        Assert.Equal(DynamicIslandComponentHealth.Unavailable, kernel.Components[1].Health);
        Assert.Equal(DynamicIslandComponentHealth.Ready, kernel.Components[2].Health);

        healthy.PushNotification("Hello");
        var view = kernel.ResolveActiveView();
        Assert.Equal(IslandRenderKind.TransientExpanded, view.Kind);
        Assert.Equal("Hello", view.Expanded?.Title);
    }

    [Fact]
    public async Task FullscreenQuietQueuesNotificationsAndOpensSummaryOnExit()
    {
        using var workspace = new TestWorkspace();
        var registry = new DynamicIslandComponentRegistry();
        var notifier = new HealthyStubComponent("test.notify", 80, supportsSilentQueue: true);
        registry.Register(notifier.Descriptor, () => notifier);

        await using var kernel = new DynamicIslandKernel(registry, new ImmediateSyncContext(), workspace.Root);
        await kernel.InitializeAsync(new DynamicIslandSettings { QuietInFullscreen = true }, "Alt + Space");

        kernel.UpdateForegroundState(ForegroundOcclusionState.FullscreenQuiet);
        notifier.PushNotification("Incoming Message");

        Assert.Equal(1, kernel.FocusQueueCount);
        Assert.False(kernel.HasActiveNotification);

        kernel.UpdateForegroundState(ForegroundOcclusionState.DesktopSafe);
        var view = kernel.ResolveActiveView();
        Assert.Equal(IslandRenderKind.FocusSummary, view.Kind);
        Assert.Contains("1 条未读", view.Expanded?.Title);
    }

    [Fact]
    public async Task CollapseExpandedMediaReturnsToCompact()
    {
        using var workspace = new TestWorkspace();
        var registry = new DynamicIslandComponentRegistry();

        await using var kernel = new DynamicIslandKernel(registry, new ImmediateSyncContext(), workspace.Root);
        await kernel.InitializeAsync(new DynamicIslandSettings(), "Alt + Space");

        await kernel.HandleInteractionAsync(new IslandInteraction(IslandInteractionKind.ToggleExpand));
        Assert.Equal(IslandRenderKind.MediaExpanded, kernel.ResolveActiveView().Kind);

        kernel.CollapseExpandedMedia();
        Assert.Equal(IslandRenderKind.MediaCompact, kernel.ResolveActiveView().Kind);
    }

    [Fact]
    public async Task ClickInterruptsLeaveCollapseAndCollapseIsIdempotent()
    {
        using var workspace = new TestWorkspace();
        var registry = new DynamicIslandComponentRegistry();

        await using var kernel = new DynamicIslandKernel(registry, new ImmediateSyncContext(), workspace.Root);
        await kernel.InitializeAsync(new DynamicIslandSettings(), "Alt + Space");

        await kernel.HandleInteractionAsync(new IslandInteraction(IslandInteractionKind.ToggleExpand));
        Assert.Equal(IslandRenderKind.MediaExpanded, kernel.ResolveActiveView().Kind);

        int changes = 0;
        kernel.StateChanged += () => changes++;

        kernel.CollapseExpandedMedia();
        Assert.Equal(IslandRenderKind.MediaCompact, kernel.ResolveActiveView().Kind);
        Assert.Equal(1, changes);

        kernel.CollapseExpandedMedia();
        Assert.Equal(1, changes);

        await kernel.HandleInteractionAsync(new IslandInteraction(IslandInteractionKind.ToggleExpand));
        Assert.Equal(IslandRenderKind.MediaExpanded, kernel.ResolveActiveView().Kind);
        Assert.Equal(2, changes);
    }
}
