using DeskContainer.Windows;

namespace DeskContainer.App;

// A press over a group window normally arrives as WM_LBUTTONDOWN, which captures the pointer. Another
// window can hold that capture instead (an elevated Task Manager does), and a process at a higher
// integrity level can swallow the press. The global mouse hook still sees it, so the host starts the
// gesture itself after a short grace period and lets the polling timer follow the cursor without capture.
internal sealed partial class ApplicationHost
{
    // GetAsyncKeyState is hidden by UIPI while a higher integrity window owns the foreground, so the
    // low-level mouse hook answers first and this process falls back to the system state without it.
    public bool IsPointerButtonHeld(int virtualKey) =>
        _mouseClicks?.IsButtonHeld(virtualKey) ?? Win32.GetAsyncKeyState(virtualKey) < 0;

    private void WatchGroupPress(nint clickedWindow)
    {
        if (_menuOpen || _closing || _closeRequested || ReadOnly || _mouseClicks is null) return;
        if (_groups.Find(group => group.Handle == Win32.GetAncestor(clickedWindow, 2)) is not { } group) return;
        // The window handled the press itself whenever it is already dragging.
        if (group.IsManipulating) return;
        _pendingGroupPress = group;
        _pendingGroupPressPoint = _mouseClicks.PressPoint;
        _pendingGroupPressDue = Environment.TickCount64 + GroupPressGraceMs;
        if (!_groupPressTimerRunning)
            _groupPressTimerRunning = Win32.SetTimer(Handle, GroupPressTimer, 40, 0) != 0;
    }

    private void TickGroupPress()
    {
        if (_pendingGroupPress is not { } group)
        {
            ClearGroupPress();
            return;
        }
        if (Environment.TickCount64 < _pendingGroupPressDue) return;
        var pressPoint = _pendingGroupPressPoint;
        ClearGroupPress();
        if (!_groups.Contains(group) || group.IsManipulating || Win32.IsWindowVisible(group.Handle) == 0) return;
        // A press that was released during the grace period is a click, which the window handles itself.
        if (!IsPointerButtonHeld(DesktopMouse.PrimaryVirtualKey) || _menuOpen) return;
        if (!CanEdit)
        {
            AppLog.Write("WARN", $"分组 {group.Anchor.Id} 的鼠标拖动未能开始：主程序暂时不可编辑（Busy={Busy}，ReadOnly={ReadOnly}）。");
            return;
        }
        AppLog.Write("WARN", $"分组 {group.Anchor.Id} 未收到鼠标按下消息，改用光标轮询开始拖动。");
        group.BeginManipulationAtScreen(pressPoint);
    }

    private void ClearGroupPress()
    {
        _pendingGroupPress = null;
        if (!_groupPressTimerRunning) return;
        Win32.KillTimer(Handle, GroupPressTimer);
        _groupPressTimerRunning = false;
    }
}
