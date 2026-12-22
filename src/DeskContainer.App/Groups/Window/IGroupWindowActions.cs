using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal interface IGroupWindowActions
{
    bool CanEdit { get; }
    bool ClientAnimationsEnabled => DesktopAppearance.ClientAnimationsEnabled;
    // A higher integrity foreground window (Task Manager) makes GetAsyncKeyState report nothing, so the
    // host answers from its low-level mouse hook instead.
    bool IsPointerButtonHeld(int virtualKey) => Win32.GetAsyncKeyState(virtualKey) < 0;
    IReadOnlyList<string> VisibleMembers(DesktopGroup group);
    (GroupWindow? Group, bool Desktop) FindItemDropTarget(Win32.Point screenPoint);
    void DropItem(GroupWindow source, string name, Win32.Point screenPoint);
    bool UseDesktopOleDrag => false;
    string[]? DraggedDesktopNames => null;
    void DragGroupItem(string name, DragIcon icon) { }
    uint? DesktopDropEffect(nint data, uint allowed) => null;
    bool AcceptGroupDrop(nint data, GroupWindow? group, Win32.Point point) => false;
    bool CanAcceptGroupFiles(string[] names) => true;
    DesktopItemVisual? FindVisual(string name);
    GroupItemGrid.Metrics GetItemGridMetrics(uint dpi);
    GroupSnap CreateGroupSnap(GroupWindow group);
    void UpdateGroupSnapGlow(GroupWindow source, SnapGlow? horizontal, SnapGlow? vertical);
    void SaveGroupBounds(GroupWindow group);
    void SaveGroupCollapse(GroupWindow group, bool collapsed) { }
    void GroupPresentationChanged(GroupWindow group, bool opened) { }
    bool GroupKey(GroupWindow group, int key, bool alt) => false;
    bool IsDesktopCut(string name) => false;
    void GroupPressed(GroupWindow group) { }
    void RequestGroupAnimation(nint window) { }
    void GroupPointerLeft(GroupWindow group) { }
    GroupWindow? FindMergeTarget(GroupWindow source, Win32.Point point);
    GroupWindow? FindWindowMergeTarget(GroupWindow source, Win32.Rect proposedBounds, Win32.Point pointer = default);
    bool MergeGroups(GroupWindow source, GroupWindow target, Win32.Point dropPoint = default);
    void SelectTab(GroupWindow window, Guid tabId);
    void DropTab(GroupWindow source, Guid tabId, Win32.Point point, Win32.Rect detachedBounds);
    void ShowGroupMenu(GroupWindow group);
    void ShowGroupItemMenu(GroupWindow source, string name, Win32.Point point) { }
    void RenameGroup(Guid groupId, Win32.Rect anchor);
    void OpenItem(GroupWindow source, string name);
    void AddDroppedFiles(Guid groupId, string[] paths);
}
