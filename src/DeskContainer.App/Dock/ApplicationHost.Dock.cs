using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private DockWindow? _dock;
    private DockComposition? _dockComposition;
    private bool _triedDockComposition;

    private void ApplyDockSettings(DockSettings settings)
    {
        if (!DockPlatform.IsSupported || !settings.Enabled)
        {
            _dock?.Dispose();
            _dock = null;
            return;
        }

        try
        {
            if (_dock is null)
            {
                if (!_triedDockComposition)
                {
                    _triedDockComposition = true;
                    try { _dockComposition = new DockComposition(); }
                    catch (Exception error) { AppLog.Write("WARN", "无法初始化 Dock 磨砂底板。", error); }
                }
                _dock = new DockWindow(_shell, _dockComposition, OpenSettings,
                    (message, error) => SetStatus(message + error.Message, notify: true, exception: error));
            }
            _dock.Apply(settings);
            PlaceDock();
        }
        catch (Exception error)
        {
            _dock?.Dispose();
            _dock = null;
            SetStatus("无法启用 Dock。", notify: true, exception: error);
        }
    }

    private void PlaceDock()
    {
        if (_dock is not null) _dock.UpdatePlacement(_monitors.FirstOrDefault(monitor => monitor.Primary)?.Dpi ?? 96);
    }
}
