using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private bool _nativeDesktopMode;

    private void ToggleNativeDesktop() => RunOperation(async () =>
    {
        if (_nativeDesktopMode)
        {
            _nativeDesktopMode = false;
            _takeoverRequested = true;
            ReconnectDesktop();
            return;
        }

        // Let the recovery process restore Explorer before hiding any group windows.
        // The tray stays available as the entry point back to the managed desktop.
        await StopTakeover();
        _nativeDesktopMode = true;
        _resetShell = false;
        PlaceGroupsAboveDesktop();
        SetStatus("Windows 正在管理桌面。可在托盘中切回 DeskContainer。");
    }, allowReadOnly: true);
}
