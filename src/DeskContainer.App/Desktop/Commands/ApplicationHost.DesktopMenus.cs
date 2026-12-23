using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private DesktopShellMenu? _shellMenu;

    private NativeWindow MenuWindow
    {
        get
        {
            if (_menuWindow is not null) return _menuWindow;
            _menuWindow = new NativeWindow("DeskContainer.Menu", 0, 0x80,
                new(0, 0, 0, 0), 0, (message, wp, lp) => _shellMenu?.Forward(message, wp, lp), AppLog.WindowProcedureFailed);
            DesktopAppearance.AllowWindowDarkMode(_menuWindow.Handle, true);
            return _menuWindow;
        }
    }

    private void SyncMenuTheme(bool force = false)
    {
        bool shouldForce = force || _syncMenuTheme;
        _syncMenuTheme = false;
        DesktopAppearance.SyncSystemMenuTheme(force: shouldForce);
    }

    public void DesktopContext(DesktopIconLayer layer, Win32.Point point, bool keyboard)
    {
        if (!CanEdit || _menuOpen) return;
        string? name = keyboard ? _desktopSelection.Focus : DesktopHit(layer, point.ToLayout()).Name;
        if (name is not null) _desktopSelection.ContextTarget(name);
        else _desktopSelection.Clear();
        string[] names = name is null ? [] : _desktopSelection.Selected;
        RedrawDesktop();
        ShowShellMenu(names, point, layer.Handle, layer);
    }

    public void ShowGroupItemMenu(GroupWindow source, string name, Win32.Point point)
    {
        if (CanEdit && TakeoverCanInteract) ShowShellMenu([name], point, source.Handle, renameAnchor: source.ItemLabelAnchor(point));
    }

    private void ShowShellMenu(string[] names, Win32.Point point, nint source, DesktopIconLayer? layer = null, Win32.Rect? renameAnchor = null)
    {
        _menuOpen = true;
        nint menu = 0;
        DesktopShellMenu? shellMenu = null;
        Action? local = null;
        var view = _takeoverRead!.View;
        try
        {
            nint owner = MenuWindow.Handle;
            Win32.SetWindowPos(owner, 0, point.X, point.Y, 0, 0, 0x215); // Keep the popup owner on the cursor monitor.
            var ids = SelectionIds(_takeoverRead!, names);
            if (names.Length != 0) shellMenu = DesktopShellSession.TryCreateCachedSelectionMenu(ids, owner);
            if (shellMenu is null)
            {
                using var session = OpenCurrentDesktop(view);
                shellMenu = session.CreateMenu(names, owner, ids);
            }
            _shellMenu = shellMenu;
            menu = Win32.CreatePopupMenu();
            if (menu == 0) throw new InvalidOperationException("无法创建桌面菜单。");
            shellMenu.Populate(menu, Win32.GetKeyState(0x10) < 0, allowRename: names.Length == 1);
            var actions = names.Length == 0 ? AddDesktopLayoutMenu(shellMenu, menu) : new Dictionary<uint, Action>();
            if (CanRenameDesktopBatch(names))
            {
                const uint batchRename = 0x7000;
                if (Win32.InsertMenu(menu, 0, 0x400, batchRename, "批量重命名…") != 0)
                    actions.Add(batchRename, () => RenameDesktopBatch(names, source, point));
            }
            SyncMenuTheme();
            Win32.SetForegroundWindow(owner);
            uint command = Win32.TrackPopupMenuEx(menu, 0x102, point.X, point.Y, owner, 0);
            Win32.PostMessage(owner, 0, 0, 0);
            if (command == 0 || _resetShell || !TakeoverCanInteract) return;
            if (actions.TryGetValue(command, out var action)) local = action;
            else if (names.Length == 0 && _desktopCut.Count != 0 && _desktopClipboard.IsCurrent &&
                shellMenu.IsPaste(menu, command))
                local = () => PasteDesktopFiles();
            else if (names.Length == 1 && shellMenu.IsRename(menu, command))
                local = () => RenameDesktopFile(names[0], point, renameAnchor, source);
            else
            {
                if (names.Length == 0 && shellMenu.IsNewItem(menu, command))
                    RememberDesktopPlacement(point, null);
                nint commandOwner = names.Length == 0 ? owner : source;
                if (commandOwner != owner) Win32.SetForegroundWindow(commandOwner);
                shellMenu.Invoke(command, commandOwner, point);
                _nextTakeoverRead = 0;
            }
        }
        catch (Exception error)
        {
            string message = names.Length > 1 ? "Windows 无法为整个选区提供此菜单或命令。" : "Windows 无法打开桌面 Shell 菜单。";
            SetStatus(message, notify: true, exception: error);
            Win32.MessageBox(MenuWindow.Handle, message, "DeskContainer", 0x30);
        }
        finally
        {
            _shellMenu = null;
            if (menu != 0) Win32.DestroyMenu(menu);
            shellMenu?.Dispose();
            _menuOpen = false;
            if (layer is not null && TakeoverCanInteract && Win32.GetForegroundWindow() == MenuWindow.Handle)
                FocusDesktop(layer);
            RedrawDesktop();
        }

        if (local is not null)
        {
            try { local(); }
            catch (Exception error) { SetStatus(error.Message, notify: true, exception: error); }
        }
    }

    private Dictionary<uint, Action> AddDesktopLayoutMenu(DesktopShellMenu shellMenu, nint menu)
    {
        // Replace Explorer layout commands because the overlay owns the visible icon positions.
        shellMenu.RemoveLayoutCommands(menu);
        var actions = new Dictionary<uint, Action>();
        uint id = 0x7000;
        uint position = 0;
        int iconSize = _layout.LooseIconSizeDip ?? _nativeDesktopMetrics.IconSizeDip;
        AddSubmenu("查看(&V)", new (string, Action, bool)[]
        {
            ("大图标", () => ResizeLooseIcons(96), iconSize == 96),
            ("中等图标", () => ResizeLooseIcons(48), iconSize == 48),
            ("小图标", () => ResizeLooseIcons(32), iconSize == 32),
            ("自动排列图标", ToggleDesktopAutoArrange, _layout.AutoArrangeLooseIcons),
            ("对齐到网格", AlignDesktop, _layout.AlignLooseIcons),
            ("显示桌面图标", ToggleLooseDesktopIcons, !_layout.HideLooseIcons),
        });
        AddSubmenu("排序方式(&O)", new (string, Action, bool)[]
        {
            ("名称", () => ArrangeDesktop(LooseDisplayName, StringComparer.CurrentCultureIgnoreCase), false),
            ("项目类型", () => ArrangeDesktop(cell => (Directory.Exists(cell.Name) ? 0 : 1,
                FindLooseVisual(cell.Name, 0)?.TypeName ?? Path.GetExtension(cell.Name), LooseDisplayName(cell))), false),
            ("大小", () => ArrangeDesktop(cell => ReadSortFileInfo(cell.Name, file => file.Length, 0L)), false),
            ("修改日期", () => ArrangeDesktop(cell => ReadSortFileInfo(cell.Name, file => file.LastWriteTimeUtc, DateTime.MinValue)), false),
        });
        actions.Add(id, () => RunOperation(() => RefreshTakeover(reload: true, refreshView: true)));
        Win32.InsertMenu(menu, position++, 0x400, id++, "刷新(&E)");
        Win32.InsertMenu(menu, position++, 0xC00, 0, null);
        if (!shellMenu.UsesDesktopView)
        {
            var options = DesktopShellClipboard.DesktopPasteOptions();
            if (options.Paste) actions.Add(id, () => PasteDesktopFiles());
            Win32.InsertMenu(menu, position++, options.Paste ? 0x400u : 0x401u, id++, "粘贴(&P)");
            if (options.Shortcut)
            {
                actions.Add(id, () => PasteDesktopFiles(asShortcut: true));
                Win32.InsertMenu(menu, position++, 0x400, id, "粘贴快捷方式(&S)");
            }
            Win32.InsertMenu(menu, position, 0xC00, 0, null);
        }
        return actions;

        void AddSubmenu(string caption, IEnumerable<(string Label, Action Action, bool Checked)> items)
        {
            nint popup = Win32.CreatePopupMenu();
            if (popup == 0) throw new InvalidOperationException("无法创建桌面布局菜单。");
            if (Win32.InsertMenu(menu, position++, 0x410, (nuint)popup, caption) == 0)
            {
                Win32.DestroyMenu(popup);
                throw new InvalidOperationException("无法添加桌面布局菜单。");
            }
            foreach (var item in items)
            {
                Win32.AppendMenu(popup, item.Checked ? 8u : 0, id, item.Label);
                actions.Add(id++, item.Action);
            }
        }
    }

    private static T ReadSortFileInfo<T>(string name, Func<FileInfo, T> read, T fallback)
    {
        if (!Path.IsPathFullyQualified(name)) return fallback;
        try { return read(new FileInfo(name)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return fallback; }
    }
}
