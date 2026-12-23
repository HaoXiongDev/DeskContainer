using System.ComponentModel;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public readonly record struct WindowVisibilityState(
    long WindowHandle, uint WindowThreadId, int ProcessId, int SessionId, DateTime ProcessStartTimeUtc, bool Visible)
{
    public long ParentHandle { get; init; }

    internal bool IsSameWindow(WindowVisibilityState other) => this == (other with { Visible = Visible, ParentHandle = ParentHandle == 0 ? 0 : other.ParentHandle });

    public static WindowVisibilityState? Read(nint window)
    {
        uint threadId = NativeMethods.GetWindowThreadProcessId(window, out uint processId);
        if (threadId == 0) return null;

        try
        {
            using var process = Process.GetProcessById((int)processId);
            DateTime startTime = process.StartTime.ToUniversalTime();
            if (NativeMethods.ProcessIdToSessionId(processId, out int sessionId) == 0) return null;
            bool visible = (Win32.GetWindowLong(window, -16) & 0x10000000) != 0; // GWL_STYLE, WS_VISIBLE
            if (process.HasExited || NativeMethods.GetWindowThreadProcessId(window, out uint currentOwner) != threadId ||
                currentOwner != processId)
                return null;

            return new(window, threadId, (int)processId, sessionId, startTime, visible) { ParentHandle = Win32.GetAncestor(window, 1) };
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return null;
        }
    }
}

[JsonSerializable(typeof(WindowVisibilityState))]
internal partial class WindowVisibilityJsonContext : JsonSerializerContext;

/// <summary>Records a window visibility change before performing it. One recovery process owns each record.</summary>
public sealed class WindowVisibilityRecovery(string recordPath)
{
    public bool Hide(WindowVisibilityState expected)
    {
        return expected.Visible ? Prepare(expected) && HidePrepared(expected) :
            WindowVisibilityState.Read((nint)expected.WindowHandle) == expected;
    }

    public bool Prepare(WindowVisibilityState expected)
    {
        if (WindowVisibilityState.Read((nint)expected.WindowHandle) != expected) return false;
        WriteRecord(expected);
        return true;
    }

    public static bool HidePrepared(WindowVisibilityState expected)
    {
        nint window = (nint)expected.WindowHandle;
        if (WindowVisibilityState.Read(window) != expected) return false;
        if (expected.Visible) Win32.ShowWindow(window, 0); // SW_HIDE
        return WindowVisibilityState.Read(window) == (expected with { Visible = false });
    }

    /// <summary>Returns false when the current view is unavailable or restoration could not be confirmed.</summary>
    public bool Restore(nint currentWindow)
    {
        WindowVisibilityState original;
        try
        {
            using var stream = File.OpenRead(recordPath);
            original = JsonSerializer.Deserialize(stream, WindowVisibilityJsonContext.Default.WindowVisibilityState);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return true; }

        if (original.WindowHandle == 0 || original.ProcessId <= 0 || original.WindowThreadId == 0 ||
            original.ProcessStartTimeUtc == default)
            throw new InvalidDataException("窗口可见性恢复记录无效。");

        if (WindowVisibilityState.Read(currentWindow) is not { } current) return false;
        if (original.IsSameWindow(current) && current.Visible != original.Visible)
        {
            Win32.ShowWindow(currentWindow, original.Visible ? 4 : 0); // SW_SHOWNOACTIVATE or SW_HIDE
            if (WindowVisibilityState.Read(currentWindow) is not { } restored ||
                !original.IsSameWindow(restored) || restored.Visible != original.Visible) return false;
        }

        // A confirmed replacement window owns its own visibility.
        File.Delete(recordPath);
        return true;
    }

    private void WriteRecord(WindowVisibilityState original)
    {
        string temporary = recordPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, original, WindowVisibilityJsonContext.Default.WindowVisibilityState);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, recordPath);
        }
        finally { File.Delete(temporary); }
    }
}
