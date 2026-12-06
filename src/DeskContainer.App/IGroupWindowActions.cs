using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal interface IGroupWindowActions
{
    bool CanEdit { get; }
    bool UseTakeoverLayout { get; }
    IReadOnlyList<string> VisibleMembers(DesktopGroup group);
    bool CanDragItem(GroupWindow group, string name);
    (GroupWindow? Group, bool Desktop) FindItemDropTarget(GroupWindow source, string name, Win32.Point screenPoint);
    void DropItem(GroupWindow source, string name, Win32.Point screenPoint);
    DesktopItemVisual? FindVisual(string name);
    GroupItemGrid.Metrics GetItemGridMetrics(uint dpi);
    GroupSnap CreateGroupSnap(GroupWindow group);
    void UpdateGroupSnapGlow(GroupWindow source, SnapGlow? horizontal, SnapGlow? vertical);
    void SaveGroupBounds(GroupWindow group);
    void ShowGroupMenu(GroupWindow group);
    void ShowItemMenu(GroupWindow group, string name, Win32.Point screenPoint);
    void OpenItem(string name);
    void AddDroppedFiles(Guid groupId, string[] paths);
}
