using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal interface IGroupWindowActions
{
    bool CanEdit { get; }
    IReadOnlyList<string> VisibleMembers(DesktopGroup group);
    (GroupWindow? Group, bool Desktop) FindItemDropTarget(Win32.Point screenPoint);
    void DropItem(GroupWindow source, string name, Win32.Point screenPoint);
    DesktopItemVisual? FindVisual(string name);
    GroupItemGrid.Metrics GetItemGridMetrics(uint dpi);
    GroupSnap CreateGroupSnap(GroupWindow group);
    void UpdateGroupSnapGlow(GroupWindow source, SnapGlow? horizontal, SnapGlow? vertical);
    void SaveGroupBounds(GroupWindow group);
    GroupWindow? FindMergeTarget(GroupWindow source, Win32.Point point);
    GroupWindow? FindWindowMergeTarget(GroupWindow source, Win32.Rect proposedBounds);
    void MergeGroups(GroupWindow source, GroupWindow target);
    void SelectTab(GroupWindow window, Guid tabId);
    void DropTab(GroupWindow source, Guid tabId, Win32.Point point, Win32.Rect detachedBounds);
    void ShowGroupMenu(GroupWindow group);
    void RenameGroup(Guid groupId);
    void OpenItem(string name);
    void AddDroppedFiles(Guid groupId, string[] paths);
}
