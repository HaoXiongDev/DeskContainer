using DeskContainer.Windows;

namespace DeskContainer.App;

internal enum FileCommand
{
    None, CopyPaths, Copy, Cut, Paste, Undo, NewFolder, Delete, DeletePermanently, Rename, Refresh, Open, Properties, Menu
}

internal sealed partial class ApplicationHost
{
    internal static FileCommand ResolveFileKey(int key, bool control, bool shift, bool alt = false) => key switch
    {
        0x0D when alt => FileCommand.Properties,
        _ when alt => FileCommand.None,
        0x43 when control && shift => FileCommand.CopyPaths,
        0x43 when control => FileCommand.Copy,
        0x58 when control => FileCommand.Cut,
        0x56 when control && !shift => FileCommand.Paste,
        0x5A when control && !shift => FileCommand.Undo,
        0x4E when control && shift => FileCommand.NewFolder,
        0x2E => shift ? FileCommand.DeletePermanently : FileCommand.Delete,
        0x71 => FileCommand.Rename,
        0x74 => FileCommand.Refresh,
        0x0D => FileCommand.Open,
        0x5D => FileCommand.Menu,
        0x79 when shift => FileCommand.Menu,
        _ => FileCommand.None
    };

    public bool GroupKey(GroupWindow group, int key, bool alt)
    {
        if (!CanEdit || !TakeoverCanInteract || _menuOpen || !_groups.Contains(group)) return false;
        if (key == 0x1B && !alt)
        {
            group.ClearSelection();
            return true;
        }
        return FileKey(null, group, key, Win32.GetKeyState(0x11) < 0, Win32.GetKeyState(0x10) < 0, alt);
    }

    private bool FileKey(DesktopIconLayer? layer, GroupWindow? group, int key, bool control, bool shift, bool alt = false)
    {
        var command = ResolveFileKey(key, control, shift, alt);
        if (command == FileCommand.None) return false;
        nint owner = group?.Handle ?? layer!.Handle;
        string? focus = group is null ? _desktopSelection.Focus : group.SelectedItem;
        string[] names = group is null ? _desktopSelection.Selected : focus is null ? [] : [focus];
        switch (command)
        {
            case FileCommand.CopyPaths: CopyDesktopPaths(names, owner); break;
            case FileCommand.Copy: RunDesktopVerb(names, "copy", owner); break;
            case FileCommand.Cut: RunDesktopVerb(names, "cut", owner); break;
            case FileCommand.Properties: RunDesktopVerb(names, "properties", owner); break;
            case FileCommand.Delete:
            case FileCommand.DeletePermanently:
                RunDesktopVerb(names, "delete", owner, permanent: command == FileCommand.DeletePermanently);
                break;
            case FileCommand.Paste: PasteDesktopFiles(target: group?.Group.Id); break;
            case FileCommand.Undo:
                RunOperation(() =>
                {
                    using var session = OpenCurrentDesktop(_takeoverRead!.View);
                    using var menu = session.CreateMenu([], MenuWindow.Handle);
                    if (menu.TryInvokeUndo(MenuWindow.Handle)) ScheduleTransferRefresh();
                    return Task.CompletedTask;
                });
                break;
            case FileCommand.NewFolder:
                if (group is null) CreateDesktopFolder(layer!);
                else CreateGroupFolder(group);
                break;
            case FileCommand.Rename:
                if (CanRenameDesktopBatch(names))
                {
                    Win32.GetCursorPos(out var point);
                    RenameDesktopBatch(names, owner, point);
                }
                else if (focus is not null)
                    RenameDesktopFile(focus, renameAnchor: group?.LabelFor(focus), source: owner);
                else return false;
                break;
            case FileCommand.Refresh: RunOperation(() => RefreshTakeover(reload: true, refreshView: true)); break;
            case FileCommand.Open:
                if (group is not null && focus is not null) OpenItem(group, focus);
                else if (names.Length != 0) OpenItems(names, owner);
                else if (focus is not null) OpenItems([focus], owner);
                break;
            case FileCommand.Menu:
                if (group is not null)
                {
                    if (focus is not null && group.LabelFor(focus) is { } label)
                        ShowShellMenu(names, label.ToLayout().Center.ToWin32(), owner, renameAnchor: label);
                    else ShowGroupMenu(group);
                }
                else
                {
                    var cell = _desktopSelection.Cells.FirstOrDefault(cell => DesktopNames.Equals(cell.Name, focus));
                    DesktopContext(layer!, (cell.Name is null ? layer!.Monitor.WorkArea.Center : cell.Bounds.Center).ToWin32(), keyboard: true);
                }
                break;
        }
        return true;
    }
}
