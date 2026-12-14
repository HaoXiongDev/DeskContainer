using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows.DynamicIsland;

public enum OcclusionProbeKind
{
    DesktopSafe,
    TopOccluded,
    FullscreenQuiet,
}

public sealed record OcclusionSnapshot(
    OcclusionProbeKind Kind,
    nint ForegroundWindow,
    Win32.Rect ForegroundBounds,
    UserNotificationState NotificationState);

public sealed unsafe partial class ForegroundOcclusionMonitor : IDisposable
{
    private const uint EventSystemForeground = 0x0003;
    private const uint EventSystemMoveSizeEnd = 0x000B;
    private const uint EventSystemMinimizeStart = 0x0016;
    private const uint EventSystemMinimizeEnd = 0x0017;
    private const uint EventObjectLocationChange = 0x800B;
    private const uint WinEventOutOfContext = 0x0000;
    private const uint WinEventSkipOwnProcess = 0x0002;

    [ThreadStatic] private static nint _receiver;
    [ThreadStatic] private static uint _notifyMessage;
    [ThreadStatic] private static nint _trackedForeground;
    private static int _notifyPending;

    private readonly Thread _thread;
    private uint _threadId;
    private int _disposed;

    public ForegroundOcclusionMonitor(nint receiver, uint notifyMessage)
    {
        using var ready = new ManualResetEventSlim(false);
        _thread = new Thread(() => Run(receiver, notifyMessage, ready))
        {
            Name = "Dynamic Island Occlusion Monitor",
            IsBackground = true,
            Priority = ThreadPriority.BelowNormal,
        };
        _thread.Start();
        ready.Wait();
    }

    private void Run(nint receiver, uint notifyMessage, ManualResetEventSlim ready)
    {
        nint foregroundHook = 0;
        nint moveSizeHook = 0;
        nint minimizeHook = 0;
        nint locationHook = 0;

        try
        {
            Win32.PeekMessage(out _, 0, 0, 0, 0);
            _threadId = Win32.GetCurrentThreadId();
            _receiver = receiver;
            _notifyMessage = notifyMessage;
            _trackedForeground = Win32.GetForegroundWindow();

            uint flags = WinEventOutOfContext | WinEventSkipOwnProcess;
            foregroundHook = SetWinEventHook(EventSystemForeground, EventSystemForeground, 0, &OnWinEvent, 0, 0, flags);
            moveSizeHook = SetWinEventHook(EventSystemMoveSizeEnd, EventSystemMoveSizeEnd, 0, &OnWinEvent, 0, 0, flags);
            minimizeHook = SetWinEventHook(EventSystemMinimizeStart, EventSystemMinimizeEnd, 0, &OnWinEvent, 0, 0, flags);
            locationHook = SetWinEventHook(EventObjectLocationChange, EventObjectLocationChange, 0, &OnWinEvent, 0, 0, flags);
            ready.Set();

            while (Win32.GetMessage(out var msg, 0, 0, 0) > 0)
            {
                Win32.TranslateMessage(in msg);
                Win32.DispatchMessage(in msg);
            }
        }
        finally
        {
            if (locationHook != 0) UnhookWinEvent(locationHook);
            if (minimizeHook != 0) UnhookWinEvent(minimizeHook);
            if (moveSizeHook != 0) UnhookWinEvent(moveSizeHook);
            if (foregroundHook != 0) UnhookWinEvent(foregroundHook);
            _trackedForeground = 0;
            _notifyMessage = 0;
            _receiver = 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvStdcall)])]
    private static void OnWinEvent(
        nint hook,
        uint eventType,
        nint hwnd,
        int objectId,
        int childId,
        uint threadId,
        uint timestamp)
    {
        if (_receiver == 0 || _notifyMessage == 0)
        {
            return;
        }

        if (eventType == EventSystemForeground)
        {
            _trackedForeground = hwnd;
            PostCoalesced();
            return;
        }

        if (eventType == EventObjectLocationChange)
        {
            if (objectId != 0 || childId != 0 || hwnd == 0 || hwnd != _trackedForeground)
            {
                return;
            }
        }

        PostCoalesced();
    }

    private static void PostCoalesced()
    {
        if (Interlocked.Exchange(ref _notifyPending, 1) == 0)
        {
            if (Win32.PostMessage(_receiver, _notifyMessage, 0, 0) == 0)
            {
                Interlocked.Exchange(ref _notifyPending, 0);
            }
        }
    }

    public static void AcknowledgeNotification() => Interlocked.Exchange(ref _notifyPending, 0);

    public static OcclusionSnapshot Probe(
        MonitorGeometry targetMonitor,
        Func<nint, bool>? isOwnOrIgnoredWindow = null)
    {
        UserNotificationState quns = UserNotificationState.AcceptsNotifications;
        _ = IslandWindowInterop.SHQueryUserNotificationState(out quns);

        if (quns is UserNotificationState.Busy or UserNotificationState.RunningD3DFullScreen or UserNotificationState.PresentationMode)
        {
            nint fgFull = Win32.GetForegroundWindow();
            _ = IslandWindowInterop.TryGetExtendedFrameBounds(fgFull, out var fgFullRect);
            return new OcclusionSnapshot(OcclusionProbeKind.FullscreenQuiet, fgFull, fgFullRect, quns);
        }

        nint foreground = Win32.GetForegroundWindow();
        if (foreground == 0 || Win32.IsWindowVisible(foreground) == 0 || IslandWindowInterop.IsIconic(foreground) != 0)
        {
            return new OcclusionSnapshot(OcclusionProbeKind.DesktopSafe, foreground, default, quns);
        }

        if (NativeMethods.GetWindowThreadProcessId(foreground, out uint pid) != 0 && pid == (uint)Environment.ProcessId)
        {
            return new OcclusionSnapshot(OcclusionProbeKind.DesktopSafe, foreground, default, quns);
        }

        if (isOwnOrIgnoredWindow?.Invoke(foreground) == true || IslandWindowInterop.IsDesktopOrShellWindow(foreground))
        {
            return new OcclusionSnapshot(OcclusionProbeKind.DesktopSafe, foreground, default, quns);
        }

        if (!IslandWindowInterop.TryGetExtendedFrameBounds(foreground, out var bounds))
        {
            return new OcclusionSnapshot(OcclusionProbeKind.DesktopSafe, foreground, default, quns);
        }

        bool onTargetMonitor = bounds.Left < targetMonitor.Bounds.Right &&
            bounds.Right > targetMonitor.Bounds.Left &&
            bounds.Top < targetMonitor.Bounds.Bottom &&
            bounds.Bottom > targetMonitor.Bounds.Top;
        if (!onTargetMonitor)
        {
            return new OcclusionSnapshot(OcclusionProbeKind.DesktopSafe, foreground, bounds, quns);
        }

        const int tolerancePx = 2;
        bool coversFullScreen = bounds.Left <= targetMonitor.Bounds.Left + tolerancePx &&
            bounds.Top <= targetMonitor.Bounds.Top + tolerancePx &&
            bounds.Right >= targetMonitor.Bounds.Right - tolerancePx &&
            bounds.Bottom >= targetMonitor.Bounds.Bottom - tolerancePx;
        if (coversFullScreen)
        {
            return new OcclusionSnapshot(OcclusionProbeKind.FullscreenQuiet, foreground, bounds, quns);
        }

        int topBandPx = (int)Math.Round(48.0 * targetMonitor.Dpi / 96.0);
        int centerHalfPx = (int)Math.Round(180.0 * targetMonitor.Dpi / 96.0);
        int centerX = targetMonitor.WorkArea.Left + targetMonitor.WorkArea.Width / 2;
        bool intersectsTopCenter = bounds.Left < centerX + centerHalfPx &&
            bounds.Right > centerX - centerHalfPx &&
            bounds.Top < targetMonitor.WorkArea.Top + topBandPx &&
            bounds.Bottom > targetMonitor.WorkArea.Top;

        return new OcclusionSnapshot(
            intersectsTopCenter ? OcclusionProbeKind.TopOccluded : OcclusionProbeKind.DesktopSafe,
            foreground,
            bounds,
            quns);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (_threadId != 0)
        {
            Win32.PostThreadMessage(_threadId, 0x0012, 0, 0);
        }

        if (Environment.CurrentManagedThreadId != _thread.ManagedThreadId)
        {
            _thread.Join(1500);
        }
    }

    [LibraryImport("user32.dll")]
    private static partial nint SetWinEventHook(
        uint minimum,
        uint maximum,
        nint module,
        delegate* unmanaged[Stdcall]<nint, uint, nint, int, int, uint, uint, void> callback,
        uint processId,
        uint threadId,
        uint flags);

    [LibraryImport("user32.dll")]
    private static partial int UnhookWinEvent(nint hook);
}
