using DeskContainer.Core.DynamicIsland;

namespace DeskContainer.App.DynamicIsland;

internal sealed class DynamicIslandComponentHost : IDynamicIslandComponentHost
{
    private readonly Action<DynamicIslandComponentHost, DynamicIslandComponentStateUpdate> _onStateChanged;
    private readonly Action<DynamicIslandComponentHost> _onHealthChanged;
    private IDynamicIslandComponent? _instance;
    private bool _activated;

    public DynamicIslandComponentRegistration Registration { get; }
    public DynamicIslandComponentDescriptor Descriptor => Registration.Descriptor;
    public DynamicIslandComponentHealth Health { get; private set; } = DynamicIslandComponentHealth.Uninitialized;
    public string? HealthReason { get; private set; }
    public bool IsEnabled { get; private set; } = true;
    public bool IsActive { get; private set; }
    public int EffectivePriority { get; private set; }
    public IslandCompactPresentation? CachedCompact { get; private set; }
    public IslandExpandedPresentation? CachedExpanded { get; private set; }
    public IDynamicIslandDropReceiver? DropReceiver =>
        Health == DynamicIslandComponentHealth.Ready && IsEnabled ? _instance as IDynamicIslandDropReceiver : null;

    public DynamicIslandComponentHost(
        DynamicIslandComponentRegistration registration,
        Action<DynamicIslandComponentHost, DynamicIslandComponentStateUpdate> onStateChanged,
        Action<DynamicIslandComponentHost> onHealthChanged)
    {
        Registration = registration;
        EffectivePriority = registration.Descriptor.DefaultPriority;
        _onStateChanged = onStateChanged;
        _onHealthChanged = onHealthChanged;
    }

    public async ValueTask InitializeAsync(bool enabled, CancellationToken cancellationToken)
    {
        IsEnabled = enabled;
        try
        {
            _instance = Registration.Factory();
            if (_instance is null)
            {
                MarkFaulted("组件工厂返回空实例。", null);
                return;
            }

            var result = await _instance.InitializeAsync(this, cancellationToken).ConfigureAwait(false);
            Health = result.Health;
            HealthReason = result.Reason;
            if (Health == DynamicIslandComponentHealth.Ready && IsEnabled)
            {
                await ActivateCoreAsync(cancellationToken).ConfigureAwait(false);
            }
            else if (Health != DynamicIslandComponentHealth.Ready)
            {
                AppLog.Write("INFO", $"灵动岛组件 [{Descriptor.Id}] 自检未就绪 ({Health})：{HealthReason ?? "无说明"}");
            }
        }
        catch (Exception error)
        {
            MarkFaulted($"组件初始化异常：{error.Message}", error);
        }
        finally
        {
            SafeNotifyHealthChanged();
        }
    }

    public async ValueTask SetEnabledAsync(bool enabled, CancellationToken cancellationToken)
    {
        if (IsEnabled == enabled)
        {
            return;
        }

        IsEnabled = enabled;
        if (Health != DynamicIslandComponentHealth.Ready || _instance is null)
        {
            return;
        }

        if (enabled)
        {
            await ActivateCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await DeactivateCoreAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async ValueTask ActivateCoreAsync(CancellationToken cancellationToken)
    {
        if (_activated || _instance is null)
        {
            return;
        }

        try
        {
            await _instance.ActivateAsync(cancellationToken).ConfigureAwait(false);
            _activated = true;
            RefreshPresentationsSafe();
        }
        catch (Exception error)
        {
            MarkFaulted($"组件激活失败：{error.Message}", error);
        }
    }

    private async ValueTask DeactivateCoreAsync(CancellationToken cancellationToken)
    {
        IsActive = false;
        CachedCompact = null;
        CachedExpanded = null;
        if (!_activated || _instance is null)
        {
            return;
        }

        try
        {
            await _instance.DeactivateAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            AppLog.Write("WARN", $"灵动岛组件 [{Descriptor.Id}] 停用异常。", error);
        }
        finally
        {
            _activated = false;
        }
    }

    public IslandCompactPresentation? GetCompactSafe()
    {
        if (Health != DynamicIslandComponentHealth.Ready || !IsEnabled || _instance is null)
        {
            return null;
        }

        if (CachedCompact is not null)
        {
            return CachedCompact;
        }

        try
        {
            CachedCompact = _instance.BuildCompactPresentation();
            return CachedCompact;
        }
        catch (Exception error)
        {
            MarkFaulted($"构建紧凑视图异常：{error.Message}", error);
            return null;
        }
    }

    public IslandExpandedPresentation? GetExpandedSafe()
    {
        if (Health != DynamicIslandComponentHealth.Ready || !IsEnabled || _instance is null)
        {
            return null;
        }

        if (CachedExpanded is not null)
        {
            return CachedExpanded;
        }

        try
        {
            CachedExpanded = _instance.BuildExpandedPresentation();
            return CachedExpanded;
        }
        catch (Exception error)
        {
            MarkFaulted($"构建展开视图异常：{error.Message}", error);
            return null;
        }
    }

    public async ValueTask HandleInteractionSafeAsync(IslandInteraction interaction, CancellationToken cancellationToken)
    {
        if (Health != DynamicIslandComponentHealth.Ready || !IsEnabled || _instance is null)
        {
            return;
        }

        try
        {
            await _instance.HandleInteractionAsync(interaction, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            MarkFaulted($"处理交互事件异常：{error.Message}", error);
        }
    }

    public bool CanAcceptFilesSafe(IReadOnlyList<string> paths)
    {
        if (DropReceiver is not { } receiver)
        {
            return false;
        }

        try
        {
            return receiver.CanAcceptFiles(paths);
        }
        catch (Exception error)
        {
            MarkFaulted($"检查拖放文件异常：{error.Message}", error);
            return false;
        }
    }

    public IslandDropPrompt? GetDragOverPromptSafe(IReadOnlyList<string> paths)
    {
        if (DropReceiver is not { } receiver)
        {
            return null;
        }

        try
        {
            return receiver.GetDragOverPrompt(paths);
        }
        catch (Exception error)
        {
            MarkFaulted($"获取拖放提示异常：{error.Message}", error);
            return null;
        }
    }

    public async ValueTask HandleFilesDroppedSafeAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (DropReceiver is not { } receiver)
        {
            return;
        }

        try
        {
            await receiver.HandleFilesDroppedAsync(paths, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception error)
        {
            MarkFaulted($"处理拖入文件异常：{error.Message}", error);
        }
    }

    public void ReportStateChanged(DynamicIslandComponentStateUpdate update)
    {
        if (Health != DynamicIslandComponentHealth.Ready || !IsEnabled)
        {
            return;
        }

        try
        {
            IsActive = update.IsActive;
            EffectivePriority = update.PriorityOverride ?? Descriptor.DefaultPriority;
            if (update.Compact is not null || !update.IsActive)
            {
                CachedCompact = update.Compact;
            }

            if (update.Expanded is not null || !update.IsActive)
            {
                CachedExpanded = update.Expanded;
            }

            _onStateChanged(this, update);
        }
        catch (Exception error)
        {
            MarkFaulted($"状态上报回调异常：{error.Message}", error);
        }
    }

    public void ReportHealthChanged(DynamicIslandComponentHealth health, string? reason = null)
    {
        Health = health;
        HealthReason = reason;
        if (health != DynamicIslandComponentHealth.Ready)
        {
            IsActive = false;
            CachedCompact = null;
            CachedExpanded = null;
        }

        SafeNotifyHealthChanged();
    }

    public void Log(string level, string message, Exception? exception = null) =>
        AppLog.Write(level, $"[Island:{Descriptor.Id}] {message}", exception);

    private void RefreshPresentationsSafe()
    {
        if (_instance is null) return;
        try
        {
            CachedCompact = _instance.BuildCompactPresentation();
            CachedExpanded = _instance.BuildExpandedPresentation();
        }
        catch (Exception error)
        {
            MarkFaulted($"刷新初始视图异常：{error.Message}", error);
        }
    }

    private void MarkFaulted(string reason, Exception? exception)
    {
        Health = DynamicIslandComponentHealth.Faulted;
        HealthReason = reason;
        IsActive = false;
        CachedCompact = null;
        CachedExpanded = null;
        AppLog.Write("ERROR", $"灵动岛组件 [{Descriptor.Id}] 已隔离：{reason}", exception);
        SafeNotifyHealthChanged();
    }

    private void SafeNotifyHealthChanged()
    {
        try
        {
            _onHealthChanged(this);
        }
        catch (Exception error)
        {
            AppLog.Write("WARN", $"通知组件健康变更失败 [{Descriptor.Id}]。", error);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await DeactivateCoreAsync(CancellationToken.None).ConfigureAwait(false);
        if (_instance is not null)
        {
            try
            {
                await _instance.DisposeAsync().ConfigureAwait(false);
            }
            catch (Exception error)
            {
                AppLog.Write("WARN", $"灵动岛组件 [{Descriptor.Id}] 释放异常。", error);
            }
            finally
            {
                _instance = null;
                Health = DynamicIslandComponentHealth.Disposed;
            }
        }
    }
}
