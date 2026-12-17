using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed partial class FileDropTarget
{
    private Func<Win32.Point, string?>? _applicationAt;
    private Func<string?, string?>? _showApplication;
    private IFileDropTarget? _application;
    private string? _candidate;
    private uint _allowed;
    private bool _confirmed, _checking;
    internal Func<string, IFileDropTarget?>? ResolveApplication { get; set; }

    public void ConfigureApplicationDrop(Func<Win32.Point, string?> applicationAt,
        Func<string?, string?> showApplication)
    {
        _applicationAt = applicationAt;
        _showApplication = showApplication;
        ResolveApplication = name => DesktopShellSession.IsApplication(name, _window)
            ? DesktopDropTarget.ResolveShellTarget(_window, name) : null;
    }

    private string? CandidateAt(Win32.Point point)
    {
        string? name = _applicationAt?.Invoke(point);
        return name is not null && _paths?.Contains(name, StringComparer.OrdinalIgnoreCase) != true ? name : null;
    }

    private bool UpdateApplication(uint keys, Win32.Point point, ref uint effect)
    {
        if (_checking) return false;
        string? name = (keys & 3) == 1 ? CandidateAt(point) : null;
        bool entering = !StringComparer.OrdinalIgnoreCase.Equals(name, _candidate);
        if (entering)
        {
            ClearApplication();
            if (name is null) return false;
            _candidate = name;
            _checking = true;
            try { _application = ResolveApplication!(name); }
            catch (DesktopShellException) { return false; }
            finally { _checking = false; }
        }
        if (name is null || _application is null) return false;
        uint offered = _allowed;
        int result = entering ? _application.DragEnter(_currentData, keys, point, ref offered)
            : _application.DragOver(keys, point, ref offered);
        uint accepted = result < 0 ? 0 : DesktopDropTarget.ChooseEffect(offered & _allowed, keys);
        if (accepted == 0)
        {
            ReleaseApplication();
            return false;
        }
        effect = accepted;
        if (!_confirmed)
        {
            _confirmed = true;
            _highlight(null);
            _previewAt?.Invoke(null);
            string label = _showApplication!(name) ?? Path.GetFileNameWithoutExtension(name);
            ShellDropDescription.OpenWith(_currentData, label, accepted);
            ShellDropDescription.RefreshDragWindow(_currentData);
        }
        return true;
    }

    private int DropApplication(nint data, uint keys, Win32.Point point, ref uint effect)
    {
        // Only deliver to the application that was highlighted at release.
        effect = 0;
        uint? local = _localEffect?.Invoke(data, _allowed);
        if (local == 0 || (local is null && !_canDrop()) || !DesktopDropTarget.SameData(data, _currentData) ||
            !StringComparer.OrdinalIgnoreCase.Equals(_candidate, CandidateAt(point))) return 0;

        var target = _application!;
        _application = null;
        try
        {
            effect = _allowed;
            int result = target.Drop(data, keys | 1, point, ref effect);
            effect = result < 0 ? 0 : DesktopDropTarget.ChooseEffect(effect & _allowed, keys);
            return result;
        }
        finally { ComRelease.FinalRelease(target); }
    }

    private void ReleaseApplication()
    {
        var target = _application;
        _application = null;
        try { target?.DragLeave(); }
        finally { ComRelease.FinalRelease(target); }
        if (_confirmed) _showApplication!(null);
        _confirmed = false;
        if (_currentData != 0)
        {
            ShellDropDescription.Reset(_currentData);
            ShellDropDescription.RefreshDragWindow(_currentData);
        }
    }

    private void ClearApplication()
    {
        _candidate = null;
        if (_application is not null || _confirmed) ReleaseApplication();
    }
}
