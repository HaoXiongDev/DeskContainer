using System.Diagnostics;
using System.Globalization;
using DeskContainer.Windows;
using Microsoft.Win32.SafeHandles;
using static DeskContainer.Guardian.GuardianProtocol;

namespace DeskContainer.App;

internal sealed class DesktopTakeoverWatch(Process process, EventWaitHandle restore, DesktopIconViewState view) : IDisposable
{
    public bool HasExited => process.HasExited;

    public static async Task<DesktopTakeoverWatch> Start(DesktopIconViewState view,
        CancellationToken sessionEnding, Action<DesktopTakeoverWatch> starting)
    {
        using var owner = Process.GetCurrentProcess();
        var token = Guid.NewGuid();
        string prefix = EventPrefix(token);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".ready");
        var restore = new EventWaitHandle(false, EventResetMode.ManualReset, prefix + ".restore");
        DesktopTakeoverWatch? watch = null;
        try
        {
            sessionEnding.ThrowIfCancellationRequested();
            string path = Path.Combine(AppContext.BaseDirectory, "DeskGuardian.exe");
            var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
            foreach (string arg in new[] { "--launch", owner.Id.ToString(CultureInfo.InvariantCulture),
                owner.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                view.IconWindow.ToString(CultureInfo.InvariantCulture), token.ToString("N") })
                info.ArgumentList.Add(arg);
            using var launcher = Process.Start(info) ?? throw new InvalidOperationException("无法启动桌面图标恢复进程。");
            await launcher.WaitForExitAsync(sessionEnding).WaitAsync(GuardianTimeout, sessionEnding);
            if (launcher.ExitCode <= 1) throw new InvalidOperationException("桌面图标恢复进程启动失败。");
            var guardian = Process.GetProcessById(launcher.ExitCode);
            watch = new(guardian, restore, view);
            starting(watch);
            using var exited = new ProcessExitHandle(guardian);
            if (await Task.Run(() => WaitHandle.WaitAny([ready, exited], GuardianTimeout)) != 0 || guardian.HasExited)
                throw new InvalidOperationException("桌面图标恢复进程未就绪。");
            sessionEnding.ThrowIfCancellationRequested();
            if (watch.ReadCurrent() is not { } state || state.Visible != view.IconWindowVisible ||
                !new WindowVisibilityRecovery(RecordPath(view.SessionId)).Hide(state) || guardian.HasExited)
                throw new InvalidOperationException("Explorer 图标层未完成交接。");
            return watch;
        }
        catch (Exception error)
        {
            if (watch is null)
            {
                restore.Set();
                restore.Dispose();
            }
            else
            {
                try { await watch.Stop(); }
                finally { watch.Dispose(); }
            }
            if (error is OperationCanceledException) throw;
            throw new InvalidOperationException("无法安全接管桌面图标。", error);
        }
    }

    private WindowVisibilityState? ReadCurrent() =>
        WindowVisibilityState.Read(view.IconWindow) is { } state && state.ParentHandle == view.ViewWindow &&
        state.ProcessId == view.ExplorerProcessId && state.ProcessStartTimeUtc == view.ExplorerStartTimeUtc &&
        state.SessionId == view.SessionId && Win32.HasClass(view.ViewWindow, "SHELLDLL_DefView") &&
        Win32.HasClass(view.IconWindow, "SysListView32") ? state : null;

    public bool Maintain()
    {
        if (HasExited || Win32.IsWindow(view.IconWindow) == 0) return false;
        if (Win32.IsWindowVisible(view.IconWindow) == 0) return true;
        return view.IconWindowVisible && ReadCurrent() is { Visible: true } current &&
            !HasExited && WindowVisibilityRecovery.HidePrepared(current);
    }

    public bool RecoverAfterExit()
    {
        if (!HasExited) return false;
        try { return RecoverPending(view); }
        catch (Exception error)
        {
            AppLog.Write("WARN", "守护进程退出后恢复桌面失败。", error);
            return false;
        }
    }

    private bool ConfirmExit() =>
        process.ExitCode == 0 && !File.Exists(RecordPath(view.SessionId)) || RecoverAfterExit();

    public async Task<bool> Stop()
    {
        restore.Set();
        using var timeout = new CancellationTokenSource(GuardianTimeout);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { return false; }
        return ConfirmExit();
    }

    public bool StopForSessionEnd()
    {
        restore.Set();
        return process.WaitForExit(2500) && ConfirmExit();
    }

    public void Dispose()
    {
        restore.Set();
        restore.Dispose();
        process.Dispose();
    }

    public static bool RecoverPending(DesktopIconViewState view)
    {
        using var gate = new Mutex(false, LockName);
        if (!Enter(gate)) return false;
        try
        {
            return RecoverVisibility(view) && new DesktopIconClip(view.SessionId).Restore(view);
        }
        finally { gate.ReleaseMutex(); }
    }

    private static bool RecoverVisibility(DesktopIconViewState view) =>
        new WindowVisibilityRecovery(RecordPath(view.SessionId, full: true)).Restore(view.IconWindow) &&
        new WindowVisibilityRecovery(RecordPath(view.SessionId, full: false)).Restore(view.ViewWindow);

    private sealed class ProcessExitHandle : WaitHandle
    {
        public ProcessExitHandle(Process target) => SafeWaitHandle = new SafeWaitHandle(target.SafeHandle.DangerousGetHandle(), ownsHandle: false);
    }
}
