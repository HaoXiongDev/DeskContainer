using DeskContainer.Core.DynamicIsland;

namespace DeskContainer.App.DynamicIsland;

internal enum IslandRenderKind
{
    Hidden,
    MediaCompact,
    MediaExpanded,
    TransientExpanded,
    FocusSummary,
}

internal sealed record IslandActiveView(
    IslandRenderKind Kind,
    string ContentKey,
    DynamicIslandComponentHost? SourceComponent,
    IslandExpandedPresentation? Expanded,
    bool IsGhostClickThrough);

internal sealed class DynamicIslandKernel : IAsyncDisposable
{
    private const string SummaryCloseAction = "__kernel.summary.close";
    private const string SummaryClearAction = "__kernel.summary.clear";
    private const string KernelDiagDismissAction = "__kernel.diag.dismiss";
    private const string KernelDiagExpandAction = "__kernel.diag.expand";

    private readonly DynamicIslandComponentRegistry _registry;
    private readonly SynchronizationContext _uiContext;
    private readonly string _catalogDirectory;
    private readonly List<DynamicIslandComponentHost> _sandboxes = [];
    private readonly List<DynamicIslandSilentNotification> _focusQueue = [];
    private readonly CancellationTokenSource _cts = new();

    private DynamicIslandSettings _settings = new();
    private ForegroundOcclusionState _foregroundState = ForegroundOcclusionState.DesktopSafe;
    private bool _isSummaryOpen;
    private bool _isAltHeld;
    private bool _mediaExpanded;
    private bool _isHovered;

    private DynamicIslandComponentHost? _transientComponent;
    private DynamicIslandTransientRequest? _transientRequest;
    private long _transientElapsedMs;
    private bool _transientExpanded;

    private DynamicIslandSilentNotification? _kernelDiagnosticToast;
    private long _kernelDiagElapsedMs;
    private bool _kernelDiagExpanded;
    private int _diagCounter;
    private string _hotkeyStatus = "Alt + Space";

    public event Action? StateChanged;

    public DynamicIslandSettings Settings => _settings;
    public ForegroundOcclusionState ForegroundState => _foregroundState;
    public int FocusQueueCount => _focusQueue.Count;
    public bool IsAltHeld => _isAltHeld;
    public bool HasActiveNotification => _transientComponent is not null || _kernelDiagnosticToast is not null;
    public bool HasVisibleContent => ResolveActiveView().Kind != IslandRenderKind.Hidden;
    public IReadOnlyList<DynamicIslandComponentHost> Components => _sandboxes;

    public DynamicIslandKernel(
        DynamicIslandComponentRegistry registry,
        SynchronizationContext uiContext,
        string catalogDirectory)
    {
        _registry = registry;
        _uiContext = uiContext;
        _catalogDirectory = catalogDirectory;
    }

    public async ValueTask InitializeAsync(DynamicIslandSettings settings, string hotkeyStatus)
    {
        _settings = settings;
        if (!settings.Enabled) _mediaExpanded = false;
        _hotkeyStatus = hotkeyStatus;

        foreach (var reg in _registry.GetRegistrations())
        {
            var sandbox = new DynamicIslandComponentHost(reg, OnComponentStateChanged, OnComponentHealthChanged);
            _sandboxes.Add(sandbox);
            bool enabled = !settings.IsComponentDisabled(reg.Descriptor.Id);
            await sandbox.InitializeAsync(enabled, _cts.Token);
        }

        ExportCatalogSnapshot();
        NotifyChanged();
    }

    public void SetHotkeyStatus(string status)
    {
        _hotkeyStatus = status;
        ExportCatalogSnapshot();
    }

    public async ValueTask ApplySettingsAsync(DynamicIslandSettings settings)
    {
        _settings = settings;
        if (!settings.Enabled) _mediaExpanded = false;
        foreach (var sandbox in _sandboxes)
        {
            bool enabled = !settings.IsComponentDisabled(sandbox.Descriptor.Id);
            await sandbox.SetEnabledAsync(enabled, _cts.Token);
        }

        if (_transientComponent is not null && (!_transientComponent.IsEnabled || _transientComponent.Health != DynamicIslandComponentHealth.Ready))
        {
            ClearTransient();
        }

        ExportCatalogSnapshot();
        NotifyChanged();
    }

    public void UpdateForegroundState(ForegroundOcclusionState next)
    {
        if (_foregroundState == next) return;

        var previous = _foregroundState;
        _foregroundState = next;

        if (previous == ForegroundOcclusionState.FullscreenQuiet &&
            next != ForegroundOcclusionState.FullscreenQuiet &&
            _focusQueue.Count > 0)
        {
            _isSummaryOpen = true;
        }

        NotifyChanged();
    }

    public void SetAltHeld(bool held)
    {
        if (_isAltHeld == held) return;
        _isAltHeld = held;
        NotifyChanged();
    }

    public void SetHovered(bool hovered)
    {
        if (_isHovered == hovered) return;
        _isHovered = hovered;
        var active = ResolveActiveView();
        if (active.SourceComponent is { } comp)
        {
            _ = comp.HandleInteractionSafeAsync(new IslandInteraction(IslandInteractionKind.HoverChanged, BoolValue: hovered), _cts.Token);
        }
    }

    public void TriggerWakeHotkey()
    {
        _isSummaryOpen = !_isSummaryOpen;
        NotifyChanged();
    }

    public void CollapseExpandedMedia()
    {
        if (!_mediaExpanded)
        {
            return;
        }

        _mediaExpanded = false;
        NotifyChanged();
    }

    public void PushDiagnosticNotification()
    {
        _diagCounter++;
        var item = new DynamicIslandSilentNotification(
            Id: $"diag-{_diagCounter}",
            AppName: "Windows 通知测试",
            Title: $"灵动岛通知接收测试 #{_diagCounter}",
            Body: "悬停可暂停倒计时，点击可展开正文，按住 Alt 可点穿下方标题栏；全屏时自动收入静音摘要队列。",
            Timestamp: DateTimeOffset.Now);

        if (_foregroundState == ForegroundOcclusionState.FullscreenQuiet && _settings.QuietInFullscreen && !_isSummaryOpen)
        {
            _focusQueue.Add(item);
            NotifyChanged();
            return;
        }

        _kernelDiagnosticToast = item;
        _kernelDiagElapsedMs = 0;
        _kernelDiagExpanded = false;
        _isSummaryOpen = false;
        NotifyChanged();
    }

    public void Tick(long deltaMs)
    {
        bool changed = false;

        if (_transientComponent is not null && _transientRequest is { DurationMs: > 0 } req)
        {
            if (!(_isHovered && req.HoverPausesTimer))
            {
                _transientElapsedMs += deltaMs;
                if (_transientElapsedMs >= req.DurationMs)
                {
                    ClearTransient();
                }

                changed = true;
            }
        }

        if (_kernelDiagnosticToast is not null)
        {
            const int diagDurationMs = 5000;
            if (!_isHovered)
            {
                _kernelDiagElapsedMs += deltaMs;
                if (_kernelDiagElapsedMs >= diagDurationMs)
                {
                    _kernelDiagnosticToast = null;
                    _kernelDiagExpanded = false;
                }

                changed = true;
            }
        }

        if (changed)
        {
            NotifyChanged();
        }
    }

    public async ValueTask HandleInteractionAsync(IslandInteraction interaction)
    {
        if (interaction.Kind == IslandInteractionKind.ClickAction)
        {
            switch (interaction.TargetId)
            {
                case SummaryCloseAction:
                    _isSummaryOpen = false;
                    NotifyChanged();
                    return;
                case SummaryClearAction:
                    _focusQueue.Clear();
                    _isSummaryOpen = false;
                    NotifyChanged();
                    return;
                case KernelDiagDismissAction:
                    _kernelDiagnosticToast = null;
                    _kernelDiagExpanded = false;
                    NotifyChanged();
                    return;
                case KernelDiagExpandAction:
                    _kernelDiagExpanded = !_kernelDiagExpanded;
                    NotifyChanged();
                    return;
            }
        }

        var view = ResolveActiveView();
        if (interaction.Kind == IslandInteractionKind.ToggleExpand)
        {
            if (view.Kind is IslandRenderKind.MediaCompact or IslandRenderKind.MediaExpanded)
            {
                _mediaExpanded = !_mediaExpanded;
                NotifyChanged();
                return;
            }

            if (view.Kind == IslandRenderKind.FocusSummary)
            {
                _isSummaryOpen = false;
                NotifyChanged();
                return;
            }

            if (_kernelDiagnosticToast is not null)
            {
                _kernelDiagExpanded = !_kernelDiagExpanded;
                NotifyChanged();
                return;
            }

            if (_transientComponent is not null && _transientRequest?.CanExpandOnClick == true)
            {
                _transientExpanded = !_transientExpanded;
                await _transientComponent.HandleInteractionSafeAsync(
                    new IslandInteraction(IslandInteractionKind.ToggleExpand, BoolValue: _transientExpanded), _cts.Token);
                NotifyChanged();
                return;
            }
        }

        if (view.SourceComponent is { } target)
        {
            await target.HandleInteractionSafeAsync(interaction, _cts.Token);
            NotifyChanged();
        }
    }

    public IslandActiveView ResolveActiveView()
    {
        if (_isSummaryOpen)
        {
            int count = _focusQueue.Count;
            string body = count > 0
                ? $"全屏期间已为您拦截 {count} 条通知，最新来自「{_focusQueue[^1].AppName}」：{_focusQueue[^1].Title}"
                : "暂无未读静音通知。按 Alt + Space 可随时关闭。";

            var actions = new List<IslandActionButton>();
            if (count > 0)
            {
                actions.Add(new IslandActionButton(SummaryClearAction, "全部标为已读", Style: IslandActionStyle.Accent));
            }

            actions.Add(new IslandActionButton(SummaryCloseAction, "关闭", Style: IslandActionStyle.Standard));

            var summary = new IslandExpandedPresentation(
                WidthDip: 386,
                HeightDip: 136,
                Title: $"专注模式静默摘要 ({count} 条未读)",
                BodyText: body,
                BodyExpanded: true,
                ShowAccentPill: true,
                CanCollapse: false,
                Actions: actions);
            return new IslandActiveView(IslandRenderKind.FocusSummary, $"summary:{count}", null, summary, false);
        }

        if (_kernelDiagnosticToast is { } diag)
        {
            double progress = Math.Clamp(1.0 - _kernelDiagElapsedMs / 5000.0, 0.0, 1.0);
            var toast = new IslandExpandedPresentation(
                WidthDip: _kernelDiagExpanded ? 410 : 378,
                HeightDip: _kernelDiagExpanded ? 132 : 112,
                Title: diag.Title,
                HeaderAppName: diag.AppName,
                HeaderTimestamp: "刚刚",
                BodyText: diag.Body,
                BodyExpanded: _kernelDiagExpanded,
                Graphic: new IslandVisualGraphic(IslandGraphicKind.Notification, 0xFF0078D4u),
                CanCollapse: false,
                FooterHint: _foregroundState == ForegroundOcclusionState.TopOccluded
                    ? "按住 Alt 键可点穿操作底栏"
                    : "悬停暂停 · 点击展开",
                Actions: new IslandActionButton[]
                {
                    new(KernelDiagExpandAction, _kernelDiagExpanded ? "收起正文" : "展开详情", Style: IslandActionStyle.Standard),
                    new(KernelDiagDismissAction, "清除", Style: IslandActionStyle.Accent),
                },
                CountdownProgress: progress);
            return new IslandActiveView(IslandRenderKind.TransientExpanded, $"diag:{diag.Id}:{_kernelDiagExpanded}", null, toast, false);
        }

        if (_transientComponent is { Health: DynamicIslandComponentHealth.Ready, IsEnabled: true } transient &&
            transient.GetExpandedSafe() is { } exp)
        {
            double? progress = _transientRequest is { DurationMs: > 0 } req
                ? Math.Clamp(1.0 - (double)_transientElapsedMs / req.DurationMs, 0.0, 1.0)
                : null;
            var withProgress = progress.HasValue && exp.CountdownProgress is null
                ? exp with { CountdownProgress = progress }
                : exp;
            return new IslandActiveView(
                IslandRenderKind.TransientExpanded,
                $"t-exp:{transient.Descriptor.Id}:{_transientExpanded}",
                transient,
                withProgress,
                _transientRequest?.GhostClickThrough == true);
        }

        if (!_settings.Enabled || (_settings.QuietInFullscreen && _foregroundState == ForegroundOcclusionState.FullscreenQuiet))
        {
            return new IslandActiveView(IslandRenderKind.Hidden, "hidden", null, null, true);
        }

        return _mediaExpanded
            ? new IslandActiveView(IslandRenderKind.MediaExpanded, "media-expanded", null, null, false)
            : new IslandActiveView(IslandRenderKind.MediaCompact, "media-compact", null, null, false);
    }

    private void OnComponentStateChanged(DynamicIslandComponentHost sender, DynamicIslandComponentStateUpdate update)
    {
        _uiContext.Post(_ =>
        {
            if (_cts.IsCancellationRequested) return;

            if (update.DismissTransient && _transientComponent == sender)
            {
                ClearTransient();
            }

            if (update.SilentNotification is { } silent &&
                _foregroundState == ForegroundOcclusionState.FullscreenQuiet &&
                _settings.QuietInFullscreen &&
                !_isSummaryOpen &&
                sender.Descriptor.Capabilities.HasFlag(DynamicIslandComponentCapabilities.FullscreenSilentQueue))
            {
                _focusQueue.Add(silent);
                NotifyChanged();
                return;
            }

            if (update.TransientRequest is { } req)
            {
                if (_foregroundState == ForegroundOcclusionState.FullscreenQuiet && _settings.QuietInFullscreen && !_isSummaryOpen)
                {
                    if (update.SilentNotification is { } queued &&
                        sender.Descriptor.Capabilities.HasFlag(DynamicIslandComponentCapabilities.FullscreenSilentQueue))
                    {
                        _focusQueue.Add(queued);
                    }

                    NotifyChanged();
                    return;
                }

                _transientComponent = sender;
                _transientRequest = req;
                _transientElapsedMs = 0;
                _transientExpanded = false;
            }

            NotifyChanged();
        }, null);
    }

    private void OnComponentHealthChanged(DynamicIslandComponentHost sender)
    {
        _uiContext.Post(_ =>
        {
            if (_cts.IsCancellationRequested) return;
            if (_transientComponent == sender && sender.Health != DynamicIslandComponentHealth.Ready)
            {
                ClearTransient();
            }

            ExportCatalogSnapshot();
            NotifyChanged();
        }, null);
    }

    private void ClearTransient()
    {
        _transientComponent = null;
        _transientRequest = null;
        _transientElapsedMs = 0;
        _transientExpanded = false;
    }

    private void ExportCatalogSnapshot()
    {
        try
        {
            var catalog = new DynamicIslandComponentCatalog
            {
                HotkeyStatus = _hotkeyStatus,
                Components = _sandboxes.Select(s => new DynamicIslandComponentCatalogEntry
                {
                    Id = s.Descriptor.Id,
                    DisplayName = s.Descriptor.DisplayName,
                    Description = s.Descriptor.Description,
                    Category = s.Descriptor.Category,
                    Health = s.Health,
                    HealthReason = s.HealthReason,
                    DefaultPriority = s.Descriptor.DefaultPriority,
                    SupportsFullscreenSilentQueue = s.Descriptor.Capabilities.HasFlag(DynamicIslandComponentCapabilities.FullscreenSilentQueue),
                    SupportsDropTarget = s.Descriptor.Capabilities.HasFlag(DynamicIslandComponentCapabilities.DropTarget),
                }).ToList(),
            };
            DynamicIslandCatalogStore.Save(_catalogDirectory, catalog);
        }
        catch (Exception error)
        {
            AppLog.Write("WARN", "导出灵动岛组件目录快照失败。", error);
        }
    }

    private void NotifyChanged() => StateChanged?.Invoke();

    public async ValueTask DisposeAsync()
    {
        _cts.Cancel();
        foreach (var sandbox in _sandboxes)
        {
            await sandbox.DisposeAsync();
        }

        _sandboxes.Clear();
        _cts.Dispose();
    }
}
