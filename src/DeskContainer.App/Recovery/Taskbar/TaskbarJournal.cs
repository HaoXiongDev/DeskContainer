using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed record TaskbarJournal(bool AutoHide, WindowVisibilityState[] Bars)
{
    private static readonly string FilePath = Path.Combine(Environment.GetFolderPath(
        Environment.SpecialFolder.LocalApplicationData), "DeskContainer", $"taskbar-{Session()}.json");

    private static int Session()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    internal static bool Pending => File.Exists(FilePath);

    internal static TaskbarJournal Prepare()
    {
        var bars = TaskbarShell.Taskbars().Select(h => WindowVisibilityState.Read(h)
            ?? throw new InvalidOperationException("无法识别 Explorer 任务栏。")).ToArray();
        if (bars.Length == 0 || !Win32.HasClass((nint)bars[0].WindowHandle, "Shell_TrayWnd") ||
            bars.Any(w => !w.Visible)) throw new InvalidOperationException("系统任务栏未就绪或已被其他程序隐藏。");
        var record = new TaskbarJournal(TaskbarShell.AutoHide, bars);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        using (var stream = new FileStream(FilePath + ".tmp", FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, record, TaskbarJson.Default.TaskbarJournal);
            stream.Flush(true);
        }
        File.Move(FilePath + ".tmp", FilePath);
        return record;
    }

    internal bool HideAndCheck()
    {
        var windows = TaskbarShell.Taskbars().ToHashSet();
        if (windows.Count != Bars.Length) throw new InvalidOperationException("任务栏数量已改变。");
        bool hidden = true;
        foreach (var original in Bars)
        {
            nint hwnd = (nint)original.WindowHandle;
            var current = WindowVisibilityState.Read(hwnd);
            if (!windows.Contains(hwnd) || current is null || (current.Value with { Visible = original.Visible }) != original)
                throw new InvalidOperationException("Explorer 任务栏已替换。");
            if (!current.Value.Visible) continue;
            hidden = false;
            TaskbarShell.SetVisible(hwnd, false);
        }
        return hidden;
    }

    internal static void RecoverPending()
    {
        if (!Pending) return;
        using var gate = new Mutex(false, TaskbarGuard.LockName);
        try { if (!gate.WaitOne(0)) return; }
        catch (AbandonedMutexException) { }
        try { Restore(); }
        finally { gate.ReleaseMutex(); }
    }

    internal static bool RestoreWindow(WindowVisibilityState original, bool reassert = false)
    {
        nint hwnd = (nint)original.WindowHandle;
        if (WindowVisibilityState.Read(hwnd) is not { } current) return false;
        if ((current with { Visible = original.Visible }) != original) return true;
        if (!reassert && current.Visible == original.Visible) return true;
        TaskbarShell.SetVisible(hwnd, original.Visible);
        return false;
    }

    internal static void Restore()
    {
        if (!Pending) return;
        var record = JsonSerializer.Deserialize(File.ReadAllBytes(FilePath), TaskbarJson.Default.TaskbarJournal)
            ?? throw new InvalidDataException("任务栏恢复记录损坏。");
        int stableReads = 0;
        for (int attempt = 0; attempt < 35; attempt++)
        {
            var windows = TaskbarShell.Taskbars().ToArray();
            if (windows.Any(w => Win32.HasClass(w, "Shell_TrayWnd")))
            {
                if (!record.AutoHide && TaskbarShell.AutoHide) TaskbarShell.AutoHide = false;
                bool restored = true;
                foreach (var original in record.Bars)
                {
                    nint hwnd = (nint)original.WindowHandle;
                    if (!windows.Contains(hwnd)) continue;
                    // Queue the original state behind any outstanding async hide,
                    // even when the current snapshot already appears restored.
                    restored &= RestoreWindow(original, reassert: attempt == 0);
                }
                stableReads = restored && (record.AutoHide || !TaskbarShell.AutoHide) ? stableReads + 1 : 0;
                if (stableReads >= 6)
                {
                    File.Delete(FilePath);
                    return;
                }
            }
            else stableReads = 0;
            Thread.Sleep(100);
        }
        throw new InvalidOperationException("原生任务栏恢复尚未确认。");
    }
}

[JsonSerializable(typeof(TaskbarJournal))]
internal partial class TaskbarJson : JsonSerializerContext;
