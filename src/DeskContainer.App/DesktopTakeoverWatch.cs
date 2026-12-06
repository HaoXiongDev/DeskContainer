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

    public static async Task<DesktopTakeoverWatch> Start(DesktopIconViewState view)
    {
        using var owner = Process.GetCurrentProcess();
        string eventPrefix = @"Local\DeskContainer.DesktopTakeover." + Guid.NewGuid().ToString("N");
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, eventPrefix + ".ready");
        var restore = new EventWaitHandle(false, EventResetMode.ManualReset, eventPrefix + ".restore");
        DesktopTakeoverWatch? watch = null;
        try
        {
            var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
            if (string.Equals(Path.GetFileNameWithoutExtension(info.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
                info.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
            foreach (string arg in new[] { WatchSwitch, owner.Id.ToString(CultureInfo.InvariantCulture),
                owner.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),
                view.ViewWindow.ToString(CultureInfo.InvariantCulture), view.ExplorerProcessId.ToString(CultureInfo.InvariantCulture),
                view.ExplorerStartTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture), eventPrefix })
                info.ArgumentList.Add(arg);
            var child = Process.Start(info) ?? throw new InvalidOperationException("无法启动桌面图标恢复进程。");
            watch = new(child, restore);
            using var exited = new ProcessExitHandle(child);
            if (await Task.Run(() => WaitHandle.WaitAny([ready, exited], Timeout)) != 0 || child.HasExited)
                throw new InvalidOperationException("恢复进程未能确认桌面图标已交接。");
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

    public void Dispose()
    {
        restore.Set();
        restore.Dispose();
        process.Dispose();
    }

    public static bool RecoverPending(nint currentView, int sessionId)
    {
        string path = RecordPath(sessionId);
        using var gate = new Mutex(false, LockName);
        if (!Enter(gate)) return false;
        try { return new WindowVisibilityRecovery(path).Restore(currentView); }
        finally { gate.ReleaseMutex(); }
    }

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 1;
        if (args is not [WatchSwitch, var ownerId, var ownerStarted, var viewHandle, var explorerId, var explorerStarted, var prefix])
            return false;

        try
        {
            using var owner = Process.GetProcessById(int.Parse(ownerId, CultureInfo.InvariantCulture));
            using var self = Process.GetCurrentProcess();
            if (owner.SessionId != self.SessionId || owner.StartTime.ToUniversalTime().Ticks != long.Parse(ownerStarted, CultureInfo.InvariantCulture))
                return true;
            using var ownerExit = new ProcessExitHandle(owner);
            using var ready = EventWaitHandle.OpenExisting(prefix + ".ready");
            using var restore = EventWaitHandle.OpenExisting(prefix + ".restore");
            using var gate = new Mutex(false, LockName);
            if (!Enter(gate)) return true;
            try
            {
                string path = RecordPath(self.SessionId);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var recovery = new WindowVisibilityRecovery(path);
                using var session = DesktopShellSession.Open();
                var view = session.ReadIconViewState();
                if (view is not { } state || state.ViewWindow != nint.Parse(viewHandle, CultureInfo.InvariantCulture) ||
                    state.ExplorerProcessId != int.Parse(explorerId, CultureInfo.InvariantCulture) ||
                    state.ExplorerStartTimeUtc.Ticks != long.Parse(explorerStarted, CultureInfo.InvariantCulture) ||
                    !recovery.Restore(state.ViewWindow) || ownerExit.WaitOne(0) || restore.WaitOne(0) ||
                    session.ReadIconViewState() is not { } baseline || WindowVisibilityState.Read(state.ViewWindow) is not { } visibility)
                    return true;

                bool hidden = false;
                bool restored;
                try
                {
                    hidden = !baseline.IconWindowVisible || recovery.Hide(visibility);
                    if (hidden)
                    {
                        ready.Set();
                        WaitHandle.WaitAny([restore, ownerExit]);
                    }
                }
                finally { restored = RestoreCurrent(recovery); }
                exitCode = hidden && restored ? 0 : 1;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception error) { AppLog.Write("WARN", "桌面图标恢复进程退出。", error); }
        return true;
    }

    private static bool RestoreCurrent(WindowVisibilityRecovery recovery)
    {
        try
        {
            using var session = DesktopShellSession.Open();
            return recovery.Restore(session.ReadIconViewState()?.ViewWindow ?? 0);
        }
        catch (DesktopShellException) { return false; }
    }

    private static string RecordPath(int sessionId) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer", $"desktop-takeover-{sessionId}.json");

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
