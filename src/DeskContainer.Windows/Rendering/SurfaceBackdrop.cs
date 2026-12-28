using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;

namespace DeskContainer.Windows;

public sealed class SurfaceBackdrop : IDisposable
{
    private readonly ICompositionSupportsSystemBackdrop _target;
    private readonly ISystemBackdropControllerWithTargets _controller;
    private readonly SystemBackdropConfiguration _configuration = new() { IsInputActive = true };
    public bool Attached { get; private set; }

    public static bool Available => OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
        MicaController.IsSupported() && DesktopAcrylicController.IsSupported();

    public SurfaceBackdrop(DesktopSurfaceWindow window, bool mica)
    {
        _target = window.BackdropTarget;
        _controller = mica ? new MicaController() : new DesktopAcrylicController();
        try { _controller.SetSystemBackdropConfiguration(_configuration); }
        catch
        {
            _controller.Dispose();
            throw;
        }
    }

    public void Show(bool light)
    {
        _configuration.Theme = light ? SystemBackdropTheme.Light : SystemBackdropTheme.Dark;
        if (Attached) return;
        if (!_controller.AddSystemBackdropTarget(_target))
            throw new InvalidOperationException("无法启用桌面胶囊背景材质。");
        Attached = true;
    }

    public void Hide()
    {
        if (!Attached) return;
        _controller.RemoveSystemBackdropTarget(_target);
        Attached = false;
    }

    public void Dispose() => _controller.Dispose();
}
