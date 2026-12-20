using System.Diagnostics;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class TaskbarSignals(string prefix) : IDisposable
{
    internal EventWaitHandle Stop { get; } = new(false, EventResetMode.ManualReset, prefix + ".stop");
    internal EventWaitHandle Pulse { get; } = new(false, EventResetMode.AutoReset, prefix + ".pulse");
    internal EventWaitHandle Active { get; } = new(false, EventResetMode.ManualReset, prefix + ".active");

    public void Dispose()
    {
        Stop.Dispose();
        Pulse.Dispose();
        Active.Dispose();
    }
}

internal static class TaskbarGuard
{
    internal const string Argument = "--watch-taskbar-takeover";
    internal const string LockName = @"Local\DeskContainer.TaskbarWatch";
    internal const string Prefix = @"Local\DeskContainer.Taskbar.";
    private const uint Done = 0x8026;

    internal static int Run(string[] args)
    {
        if (args.Length != 5 || !int.TryParse(args[1], out int pid) || !long.TryParse(args[2], out long ticks) ||
            !Guid.TryParseExact(args[3], "N", out _) || !nint.TryParse(args[4], out nint receiver)) return 1;
        using var owner = Process.GetProcessById(pid);
        using var current = Process.GetCurrentProcess();
        if (TaskbarShell.Owner(receiver) != pid || owner.StartTime.ToUniversalTime().Ticks != ticks || owner.SessionId != current.SessionId ||
            !string.Equals(owner.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 1;
        using var signals = new TaskbarSignals(Prefix + args[3]);
        using var wake = new AutoResetEvent(false);
        NativeWindow? window = null;
        uint created = Win32.RegisterWindowMessage("TaskbarCreated");
        void Stop() => signals.Stop.Set();
        nint? Procedure(uint msg, nuint wp, nint lp)
        {
            switch (msg)
            {
                case 0x312: // hotkey
                case 0x10:
                case 0x7E:
                case 0x2E0:
                case 0x11:
                    Stop();
                    AppLog.Write("INFO", $"任务栏恢复窗口收到消息 {msg:X}。");
                    return msg == 0x11 ? 1 : 0;
                case Done:
                    Win32.PostQuitMessage(0);
                    return 0;
            }
            if (msg == created) wake.Set();
            return null;
        }

        void Failed(Exception error)
        {
            Stop();
            AppLog.WindowProcedureFailed(error);
        }

        try
        {
            var monitors = DesktopCoordinates.GetMonitors();
            foreach (var display in monitors)
                _ = DockLayout.Create(display.Bounds.ToLayout(), display.Dpi, 1);
            window = new("DeskContainer · 任务栏恢复", 0x80000000, 0x08000080, new(0, 0, 0, 0), 0, Procedure, Failed);
            nint handle = window.Handle;
            if (!TaskbarShell.RegisterRestoreKey(handle)) throw new InvalidOperationException("Ctrl+Shift+F11 恢复键不可用。");
            uint explorer = TaskbarShell.Owner(Win32.GetShellWindow());
            if (explorer == 0) return 1;
            using var events = new TaskbarEvents(explorer, () => wake.Set());
            var worker = Task.Run(() =>
            {
                try { return Protect(owner, signals, monitors.Count, wake); }
                catch (Exception error) { AppLog.Write("ERROR", "任务栏接管失败。", error); return 1; }
                finally { Win32.PostMessage(handle, Done, 0, 0); }
            });
            while (Win32.GetMessage(out var message, 0, 0, 0) > 0)
            {
                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
            Stop();
            return worker.GetAwaiter().GetResult();
        }
        finally
        {
            window?.Dispose();
        }
    }

    private static int Protect(Process owner, TaskbarSignals signals, int monitorCount, AutoResetEvent wake)
    {
        using var gate = new Mutex(false, LockName);
        try { if (!gate.WaitOne(0)) return 1; }
        catch (AbandonedMutexException) { }
        try
        {
            TaskbarJournal.Restore();
            if (WaitHandle.WaitAny([signals.Stop, signals.Pulse], 4000) != 1 || owner.HasExited) return 1;
            var record = TaskbarJournal.Prepare();
            if (!record.AutoHide) TaskbarShell.AutoHide = true;
            for (int i = 0; !record.HideAndCheck(); i++)
            {
                if (signals.Stop.WaitOne(60)) return 0;
                if (i >= 24) throw new InvalidOperationException("无法隐藏任务栏。");
            }
            if (!TaskbarShell.AutoHide) throw new InvalidOperationException("无法释放原生工作区。");
            // Auto-hide releases Explorer's work area. The dock islands are
            // overlays and must never register an AppBar.
            signals.Active.Set();
            AppLog.Write("INFO", $"已接管 {monitorCount} 屏悬浮任务栏，底部工作区差值 " +
                string.Join(", ", DesktopCoordinates.GetMonitors().Select(m => m.Bounds.Bottom - m.WorkArea.Bottom)) + " px。");
            long heartbeat = Environment.TickCount64;
            long nextCheck = heartbeat + 1500;
            long? retrySince = null;
            WaitHandle[] waits = [signals.Stop, signals.Pulse, wake];
            while (true)
            {
                int reason = WaitHandle.WaitAny(waits, 500);
                if (reason == 0) break;
                if (reason == 1) heartbeat = Environment.TickCount64;
                if (owner.HasExited || Environment.TickCount64 - heartbeat > 6000) break;
                if (reason == 2 || retrySince.HasValue || Environment.TickCount64 >= nextCheck)
                {
                    // A single Shell transition can emit many SHOW events before
                    // the async hide is processed. Coalesce them and allow readback.
                    if (record.HideAndCheck()) retrySince = null;
                    else
                    {
                        retrySince ??= Environment.TickCount64;
                        if (Environment.TickCount64 - retrySince >= 2500)
                        {
                            AppLog.Write("WARN", "系统任务栏持续可见，停止接管。");
                            break;
                        }
                        if (signals.Stop.WaitOne(80)) break;
                    }
                }
                if (Environment.TickCount64 >= nextCheck)
                {
                    nextCheck = Environment.TickCount64 + 1500;
                    if (!TaskbarShell.AutoHide) { AppLog.Write("WARN", "任务栏偏好已改变。"); break; }
                }
            }
            return 0;
        }
        finally
        {
            signals.Stop.Set();
            try
            {
                TaskbarJournal.Restore();
                AppLog.Write("INFO", "已确认 Windows 原生任务栏恢复。");
            }
            finally { gate.ReleaseMutex(); }
        }
    }
}
