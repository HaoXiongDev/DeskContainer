using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private const int TypeSearchIntervalMs = 850;
    private string _desktopSearch = "";
    private long _desktopSearchAt;

    internal void DesktopTouchSelect(DesktopIconLayer layer, GridPoint point)
    {
        if (!CanEdit || _menuOpen) return;
        if (DesktopHit(layer, point).Name is { } name) _desktopSelection.Point(name, false, false);
        else _desktopSelection.Clear();
        FocusDesktop(layer);
        RedrawDesktop();
    }

    internal void OpenAccessibleDesktopIcon(DesktopIconLayer layer, string name)
    {
        if (CanEdit && _desktopSelection.Cells.Any(cell => DesktopNames.Equals(cell.Name, name)))
            OpenItems([name], layer.Handle);
    }

    internal void SelectAccessibleDesktopIcon(DesktopIconLayer layer, string name, bool add, bool remove)
    {
        if (!CanEdit || !_desktopSelection.Cells.Any(cell => DesktopNames.Equals(cell.Name, name))) return;
        bool selected = _desktopSelection.Contains(name);
        if (remove ? selected : !add || !selected)
            _desktopSelection.Point(name, control: add || remove, shift: false);
        if (!remove) FocusDesktop(layer);
        RedrawDesktop();
    }

    // WM_CHAR supplies translated text in the active Windows keyboard layout.
    internal bool DesktopTypeSearch(char character)
    {
        if (!TakeoverCanInteract || Busy || _menuOpen || char.IsControl(character) ||
            character == ' ' || char.IsSurrogate(character)) return false;
        long now = Environment.TickCount64;
        string typed = character.ToString();
        string previous = now - _desktopSearchAt <= TypeSearchIntervalMs ? _desktopSearch : "";
        bool cycle = previous.Length == 0 || string.Equals(previous, typed, StringComparison.CurrentCultureIgnoreCase);
        _desktopSearch = cycle ? typed : previous + typed;
        _desktopSearchAt = now;
        if (_desktopSelection.SelectByPrefix(_desktopSearch, LooseDisplayName, cycle)) RedrawDesktop();
        return true;
    }

    private void CopyDesktopPaths(DesktopIconLayer layer)
    {
        var paths = _desktopSelection.Selected.Where(Path.IsPathFullyQualified).ToArray();
        if (paths.Length == 0) return;
        RunOperation(() =>
        {
            DesktopShellClipboard.SetText(layer.Handle, string.Join(Environment.NewLine, paths.Select(path => $"\"{path}\"")));
            ClearDesktopCut();
            return Task.CompletedTask;
        });
    }

    private readonly HashSet<uint> _activePastes = [];

    private async void PasteDesktopFiles(bool asShortcut = false)
    {
        if (!CanEdit) return;
        uint sequence = DesktopShellClipboard.GetClipboardSequenceNumber();
        if (!_activePastes.Add(sequence)) return;
        try
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            if (await _desktopClipboard.PasteFilesAsync(desktop, asShortcut) &&
                sequence == DesktopShellClipboard.GetClipboardSequenceNumber() && !_closeRequested)
                ClearDesktopCut();
        }
        catch (Exception error) { SetStatus(error.Message, notify: true, exception: error); }
        finally
        {
            _activePastes.Remove(sequence);
            // A cancelled batch may already have committed some files.
            if (_closeRequested) TryClose();
            else ScheduleTransferRefresh();
        }
    }

    private void ScheduleTransferRefresh()
    {
        if (!_takeoverRequested || _closeRequested) return;
        _desktopNeedsFullRead = true;
        Win32.SetTimer(Handle, DesktopChangeTimer, 150, 0);
    }

    private void CreateDesktopFolder(DesktopIconLayer layer)
    {
        RunOperation(async () =>
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var cell = _desktopSelection.Cells.FirstOrDefault(cell => DesktopNames.Equals(cell.Name, _desktopSelection.Focus));
            var position = cell.Name is null ? layer.Monitor.WorkArea.Center : cell.Bounds.Center;
            // Shell resolves name conflicts. The existing desktop importer places and renames the new folder.
            if (!DesktopShellSession.CreateFolder(desktop, "新建文件夹", layer.Handle)) return;
            RememberDesktopPlacement(position.ToWin32(), null);
            await RefreshTakeover(reload: true, refreshView: true);
        });
    }
}
