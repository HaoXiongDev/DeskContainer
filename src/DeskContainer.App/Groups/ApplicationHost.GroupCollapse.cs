using System.ComponentModel;
using System.Diagnostics;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private const uint GroupFrameMessage = 0x8009, GroupEscapeMessage = 0x800A, GroupPointerLeaveMessage = 0x800C;
    private const uint GroupFallbackTimer = 5;
    private readonly HashSet<GroupWindow> _coveredGroups = [];
    private GroupWindow? _overlayCandidate, _stackFront;
    private WindowFrameTimer? _groupFrameTimer;
    private bool _groupFramesRunning, _groupFrameTimerFailed, _watchingGroupEscape;

    public void SaveGroupCollapse(GroupWindow group, bool collapsed)
    {
        if (group.Anchor.IsCollapsed == collapsed) return;
        RunOperation(() =>
        {
            var next = LayoutStore.Copy(_layout);
            next.Groups.Single(item => item.Id == group.Anchor.Id).IsCollapsed = collapsed;
            Commit(next, refreshDesktop: false);
            AppLog.Write("INFO", $"分组 {group.Anchor.Id} 已保存为{(collapsed ? "折叠" : "固定展开")}。");
            return Task.CompletedTask;
        });
    }

    public void GroupPresentationChanged(GroupWindow group, bool opened)
    {
        if (_closing) return;
        if (opened)
        {
            var previous = _overlayCandidate;
            _overlayCandidate = group;
            if (previous is not null && previous != group && _coveredGroups.Count != 0)
                previous.DismissTemporaryExpansion();
        }
        else if (_overlayCandidate == group && group.IsCollapsed) _overlayCandidate = null;
        RefreshGroupOverlap();
    }

    public void GroupPressed(GroupWindow group)
    {
        if (_closing || _menuOpen || group.IsManipulating || !_groups.Contains(group)) return;
        if (_overlayCandidate is { IsTemporaryExpanded: true } front && front != group) DismissGroupOverlay();
        var bounds = group.RestingBounds.ToLayout();
        if (!_groups.Any(other => other != group && Win32.IsWindowVisible(other.Handle) != 0 &&
            bounds.Overlaps(other.RestingBounds.ToLayout()))) return;
        _overlayCandidate = group;
        RefreshGroupOverlap();
    }

    private void RefreshGroupOverlap()
    {
        if (_overlayCandidate is { } candidate && !_groups.Contains(candidate)) _overlayCandidate = null;
        if (_stackFront is { } previous && !_groups.Contains(previous)) _stackFront = null;
        var front = _overlayCandidate;
        var bounds = front?.RestingBounds.ToLayout();
        bool priorFront = _stackFront is not null && _coveredGroups.Count != 0;
        int count = 0;
        foreach (var other in _groups)
        {
            bool covered = other != front && bounds is { } area && Win32.IsWindowVisible(other.Handle) != 0 &&
                area.Overlaps(other.RestingBounds.ToLayout());
            if (covered)
            {
                count++;
                if (_coveredGroups.Add(other))
                    AppLog.Write("INFO", $"分组 {front!.Anchor.Id} 覆盖分组 {other.Anchor.Id}，开始原地退让。");
            }
            else if (_coveredGroups.Remove(other))
                AppLog.Write("INFO", $"分组 {other.Anchor.Id} 结束退让。");
            if (other != front) other.SetDepth(covered ? -1 : 0);
        }
        _coveredGroups.RemoveWhere(other => !_groups.Contains(other));
        front?.SetDepth(count > 0 ? 1 : 0);
        if (count > 0 && front is not null)
        {
            if (!priorFront || _stackFront != front)
            {
                _stackFront = front;
                PlaceGroupsAboveDesktop();
            }
        }
        else if (_stackFront is { } retiring && !retiring.KeepsDepthOrder)
        {
            _stackFront = null;
            PlaceGroupsAboveDesktop();
        }
        bool temporaryOverlay = count > 0 && front is { IsTemporaryExpanded: true };
        if (front is not null && temporaryOverlay && PointerIsOver(front)) front.BeginPointerTracking();
        _mouseClicks?.WatchPointerLeave(temporaryOverlay ? front!.Handle : 0, GroupPointerLeaveMessage);
        WatchGroupEscape(temporaryOverlay);
    }

    private void WatchGroupEscape(bool watch)
    {
        if (_watchingGroupEscape == watch) return;
        _watchingGroupEscape = watch;
        try { _mouseClicks?.WatchEscape(watch ? GroupEscapeMessage : 0); }
        catch (Win32Exception error) { AppLog.Write("WARN", "无法监听临时展开的 Esc 键。", error); }
    }

    public void GroupPointerLeft(GroupWindow group)
    {
        if (group != _overlayCandidate || _coveredGroups.Count == 0 || _menuOpen || group.IsManipulating ||
            _desktopDragging || !group.IsTemporaryExpanded) return;
        if (PointerIsOver(group))
        {
            group.BeginPointerTracking();
            return;
        }
        group.DismissTemporaryExpansion();
    }

    private static bool PointerIsOver(GroupWindow group) => Win32.GetCursorPos(out var pointer) != 0 &&
        Win32.GetAncestor(Win32.WindowFromPoint(pointer), 2) == group.Handle;

    private void DismissGroupOverlay()
    {
        if (_overlayCandidate is not { IsTemporaryExpanded: true } front || _coveredGroups.Count == 0 || _menuOpen ||
            front.IsManipulating || _desktopDragging) return;
        _overlayCandidate = null;
        front.DismissTemporaryExpansion();
    }

    public void RequestGroupAnimation(nint window)
    {
        if (_groupFramesRunning || _closing) return;
        int interval = DesktopCoordinates.GetFrameIntervalMs(window);
        if (!_groupFrameTimerFailed)
        {
            try
            {
                _groupFrameTimer ??= new WindowFrameTimer(Handle, GroupFrameMessage);
                _groupFrameTimer.Start(interval);
                _groupFramesRunning = true;
                return;
            }
            catch (Win32Exception error)
            {
                _groupFrameTimerFailed = true;
                AppLog.Write("WARN", "无法启动分组高精度帧时钟，已切换到窗口计时器。", error);
            }
        }
        _groupFramesRunning = Win32.SetTimer(Handle, GroupFallbackTimer, (uint)interval, 0) != 0;
    }

    private void TickGroupAnimations()
    {
        if (!_groupFramesRunning) return;
        long timestamp = Stopwatch.GetTimestamp();
        bool animating = false;
        foreach (var group in _groups) animating |= group.AdvanceAnimation(timestamp);
        if (_stackFront is { KeepsDepthOrder: false } && _coveredGroups.Count == 0)
        {
            _stackFront = null;
            PlaceGroupsAboveDesktop();
        }
        if (!animating)
        {
            _groupFrameTimer?.Stop();
            Win32.KillTimer(Handle, GroupFallbackTimer);
            _groupFramesRunning = false;
        }
    }
}
