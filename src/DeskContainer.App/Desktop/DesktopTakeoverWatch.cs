using System.Diagnostics;
using System.Globalization;
using DeskContainer.Windows;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.App;

internal sealed class DesktopTakeoverWatch(Process process, EventWaitHandle restore) : IDisposable
{
    private const string WatchSwitch = "--watch-desktop-takeover";
    private const string LockName = @"Local\DeskContainer.DesktopTakeoverWatch";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(6);

    public bool HasExited => process.HasExited;

    public static async Task<DesktopTakeoverWatch> Start(DesktopIconViewState view,
        CancellationToken sessionEnding, Action<DesktopTakeoverWatch> starting)
    {
        using var owner = Process.GetCurrentProcess();
        string eventPrefix = @"Local\DeskContainer.DesktopTakeover." + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventPrefix + ".ready");
        using var activate = new EventWaitHandle(false, EventResetMode.ManualReset, eventPrefix + ".activate");
        using var hidden = new EventWaitHandle(false, EventResetMode.ManualReset, eventPrefix + ".hidden");
        var restore = new EventWaitHandle(false, EventResetMode.ManualReset, eventPrefix + ".restore");
        DesktopTakeoverWatch? watch = null;
        try
        {
            using var ending = sessionEnding.Register(() => restore.Set());
            sessionEnding.ThrowIfCancellationRequested();
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (string.Equals(Path.GetFileNameWithoutExtension(info.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            foreach (string arg in new[] { WatchSwitch, owner.Id.ToString(CultureInfo.InvariantCulture),
                owner.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                view.ViewWindow.ToString(CultureInfo.InvariantCulture), view.ExplorerProcessId.ToString(CultureInfo.InvariantCulture),
                view.ExplorerStartTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture), view.IconWindow.ToString(CultureInfo.InvariantCulture),
                eventPrefix })
                info.ArgumentList.Add(arg);
            var child = Process.Start(info) ?? throw new InvalidOperationException("无法启动桌面图标恢复进程。");
            watch = new(child, restore);
            starting(watch);
            using var exited = new ProcessExitHandle(child);
            if (await Task.Run(() => WaitHandle.WaitAny([ready, exited], Timeout)) != 0 || child.HasExited)
                throw new InvalidOperationException("桌面图标恢复进程未就绪。");
            sessionEnding.ThrowIfCancellationRequested();
            activate.Set();
            if (await Task.Run(() => WaitHandle.WaitAny([hidden, exited], Timeout)) != 0 || child.HasExited)
                throw new InvalidOperationException("Explorer 图标层未完成交接。");
            return watch;
        }
        catch
        {
            if (watch is null) restore.Dispose();
            else
            {
                try { await watch.Stop(); }
                finally { watch.Dispose(); }
            }
            throw;
        }
    }

    public async Task<bool> Stop()
    {
        restore.Set();
        using var timeout = new CancellationTokenSource(Timeout);
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException) { return false; }
        return process.ExitCode == 0;
    }

    public bool StopForSessionEnd()
    {
        restore.Set();
        return process.WaitForExit(2500) && process.ExitCode == 0;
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

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 1;
        if (args.Length == 0 || args[0] != WatchSwitch) return false;
        if (args is not [WatchSwitch, var ownerId, var ownerStarted, var viewHandle, var explorerId, var explorerStarted,
                var iconHandle, var prefix])
            return true;

        try
        {
            using var owner = Process.GetProcessById(int.Parse(ownerId, CultureInfo.InvariantCulture));
            using var self = Process.GetCurrentProcess();
            if (owner.SessionId != self.SessionId || owner.StartTime.ToUniversalTime().Ticks != long.Parse(ownerStarted, CultureInfo.InvariantCulture))
                return true;
            using var ownerExit = new ProcessExitHandle(owner);
            using var ready = EventWaitHandle.OpenExisting(prefix + ".ready");
            using var activate = EventWaitHandle.OpenExisting(prefix + ".activate");
            using var hidden = EventWaitHandle.OpenExisting(prefix + ".hidden");
            using var restore = EventWaitHandle.OpenExisting(prefix + ".restore");
            using var gate = new Mutex(false, LockName);
            if (!Enter(gate)) return true;
            try
            {
                string path = RecordPath(self.SessionId, full: true);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var recovery = new WindowVisibilityRecovery(path);
                var groupClip = new DesktopIconClip(self.SessionId);
                using var session = DesktopShellSession.Open();
                var view = session.ReadIconViewState();
                if (view is not { } state || state.ViewWindow != nint.Parse(viewHandle, CultureInfo.InvariantCulture) ||
                    state.IconWindow != nint.Parse(iconHandle, CultureInfo.InvariantCulture) || state.SessionId != self.SessionId ||
                    state.ExplorerProcessId != int.Parse(explorerId, CultureInfo.InvariantCulture) ||
                    state.ExplorerStartTimeUtc.Ticks != long.Parse(explorerStarted, CultureInfo.InvariantCulture) ||
                    !RecoverVisibility(state) || !groupClip.Restore(state) || ownerExit.WaitOne(0) || restore.WaitOne(0) ||
                    session.ReadIconViewState() is not { } baseline)
                    return true;

                bool ran = false;
                bool restored;
                try
                {
                    ran = RunFull(recovery, session, baseline, ownerExit, restore, ready, activate, hidden);
                }
                finally { restored = RestoreCurrent(groupClip, baseline); }
                exitCode = ran && restored ? 0 : 1;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception error) { AppLog.Write("WARN", "桌面图标恢复进程退出。", error); }
        return true;
    }

    private static bool RunFull(WindowVisibilityRecovery recovery, DesktopShellSession session, DesktopIconViewState view,
        WaitHandle ownerExit, EventWaitHandle restore, EventWaitHandle ready, EventWaitHandle activate, EventWaitHandle hidden)
    {
        if (WindowVisibilityState.Read(view.IconWindow) is not { } state || state.ParentHandle != view.ViewWindow ||
            state.ProcessId != view.ExplorerProcessId || state.ProcessStartTimeUtc != view.ExplorerStartTimeUtc ||
            state.SessionId != view.SessionId || state.Visible && !recovery.Prepare(state))
            return false;

        ready.Set();
        if (WaitHandle.WaitAny([restore, ownerExit, activate], Timeout) != 2 ||
            session.ReadIconViewState() != view || !WindowVisibilityRecovery.HidePrepared(state))
            return false;

        hidden.Set();
        var signals = new WaitHandle[] { restore, ownerExit };
        while (WaitHandle.WaitAny(signals, 600) == WaitHandle.WaitTimeout)
        {
            if (WindowVisibilityState.Read(view.IconWindow) is not { } current || current with { Visible = state.Visible } != state ||
                !Win32.HasClass(view.ViewWindow, "SHELLDLL_DefView")) break;
            if (current.Visible)
            {
                if (!state.Visible) break;
                Win32.ShowWindow(view.IconWindow, 0);
            }
        }
        return true;
    }

    private static bool RestoreCurrent(DesktopIconClip clip, DesktopIconViewState baseline)
    {
        // Restore the known view directly when it still exists. In particular, the owner
        // may exit while Explorer is busy and unable to service a new COM connection.
        if (WindowVisibilityState.Read(baseline.IconWindow) is { } state &&
            state.ProcessId == baseline.ExplorerProcessId && state.ProcessStartTimeUtc == baseline.ExplorerStartTimeUtc &&
            state.ParentHandle == baseline.ViewWindow)
            return RecoverVisibility(baseline) && clip.Restore(baseline);

        try
        {
            using var session = DesktopShellSession.Open();
            return session.ReadIconViewState() is { } current && RecoverVisibility(current) && clip.Restore(current);
        }
        catch (DesktopShellException) { return false; }
    }

    private static bool RecoverVisibility(DesktopIconViewState view) =>
        new WindowVisibilityRecovery(RecordPath(view.SessionId, full: true)).Restore(view.IconWindow) &&
        new WindowVisibilityRecovery(RecordPath(view.SessionId, full: false)).Restore(view.ViewWindow);

    private static string RecordPath(int sessionId, bool full) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer",
        full ? $"desktop-full-{sessionId}.json" : $"desktop-takeover-{sessionId}.json");

    private static bool Enter(Mutex gate)
    {
        try { return gate.WaitOne(Timeout); }
        catch (AbandonedMutexException) { return true; }
    }

    private sealed class ProcessExitHandle : WaitHandle
    {
        public ProcessExitHandle(Process target) => SafeWaitHandle = new SafeWaitHandle(target.SafeHandle.DangerousGetHandle(), ownsHandle: false);
    }
}
