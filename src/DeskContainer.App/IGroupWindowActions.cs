using DeskContainer.Windows;

namespace DeskContainer.App;

internal interface IGroupWindowActions
{
    bool CanEdit { get; }
    DesktopItemVisual? FindVisual(string name);
    void SaveGroupBounds(GroupWindow group);
    void ShowGroupMenu(GroupWindow group);
    void ShowItemMenu(GroupWindow group, string name, Win32.Point screenPoint);
    void OpenItem(string name);
    void AddDroppedFiles(Guid groupId, string[] paths);
}
