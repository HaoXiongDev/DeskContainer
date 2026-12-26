using System.Diagnostics;
using System.Globalization;
using DeskContainer.Windows;
using Microsoft.Win32.SafeHandles;
using static DeskContainer.Guardian.GuardianProtocol;

namespace DeskContainer.Guardian;

internal static class Program
{
    private static int Main(string[] args)
    {
        try
        {
            if (args is not [var mode, var pid, var ticks, var handle, var nonce] ||
                !Guid.TryParseExact(nonce, "N", out var token)) return 1;

            if (mode == "--launch")
            {
                // Exit before takeover so the active guardian has no live parent in the app tree.
                var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, CreateNoWindow = true };
                foreach (string arg in new[] { "--watch", pid, ticks, handle, nonce }) info.ArgumentList.Add(arg);
                using var guardian = Process.Start(info);
                return guardian?.Id ?? 1;
            }
            if (mode != "--watch") return 1;

            using var owner = Process.GetProcessById(int.Parse(pid, CultureInfo.InvariantCulture));
            using var self = Process.GetCurrentProcess();
            using var exited = new ProcessExitHandle(owner);
            if (owner.SessionId != self.SessionId ||
                owner.StartTime.ToUniversalTime().Ticks != long.Parse(ticks, CultureInfo.InvariantCulture)) return 1;

            nint icons = nint.Parse(handle, CultureInfo.InvariantCulture);
            string prefix = EventPrefix(token);
            using var ready = EventWaitHandle.OpenExisting(prefix + ".ready");
            using var restore = EventWaitHandle.OpenExisting(prefix + ".restore");
            using var gate = new Mutex(false, LockName);
            if (!Enter(gate)) return 1;
            try
            {
                if (exited.WaitOne(0) || restore.WaitOne(0) || !IsIconView(icons)) return 1;
                var recovery = new WindowVisibilityRecovery(RecordPath(self.SessionId));
                WaitHandle[] signals = [restore, exited];
                ready.Set();
                try { WaitHandle.WaitAny(signals); }
                finally { Restore(recovery, icons); }
                return 0;
            }
            finally { gate.ReleaseMutex(); }
        }
        catch (Exception) { return 1; }
    }

    private static bool IsIconView(nint icons) => Win32.HasClass(icons, "SysListView32") &&
        Win32.HasClass(Win32.GetAncestor(icons, 1), "SHELLDLL_DefView");

    private static void Restore(WindowVisibilityRecovery recovery, nint icons)
    {
        // A destroyed view needs no ShowWindow. Leave its record for the next Shell connection.
        for (int delay = 100; IsIconView(icons); delay = Math.Min(delay * 2, 2000))
        {
            try
            {
                if (recovery.Restore(icons)) return;
            }
            catch (IOException) { }
            Thread.Sleep(delay);
        }
    }

    private sealed class ProcessExitHandle : WaitHandle
    {
        public ProcessExitHandle(Process target) => SafeWaitHandle = new SafeWaitHandle(target.SafeHandle.DangerousGetHandle(), ownsHandle: false);
    }
}
