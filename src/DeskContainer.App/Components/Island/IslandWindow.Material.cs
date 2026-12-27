using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App.Components;

internal sealed partial class IslandWindow
{
    private bool _materialAvailable = SurfaceBackdrop.Available;
    private IslandMaterial _material;
    private SurfaceBackdrop? _backdrop;

    public void SetMaterial(IslandMaterial material)
    {
        if (_material == material) return;
        HideMaterial();
        _backdrop?.Dispose();
        _backdrop = null;
        _material = material;
        _materialAvailable = SurfaceBackdrop.Available;
        ShowMaterial();
    }

    // ContentIsland backdrops cover the entire host. Only attach once the window
    // region matches the animated geometry, keeping the rest of the desktop clear.
    private void ShowMaterial()
    {
        if (!_materialAvailable || _hidden || Form == IslandForm.Sliver || _batch != null) return;
        try
        {
            _backdrop ??= new(_window, _material == IslandMaterial.Mica);
            _backdrop.Show(_light);
            _background.StopAnimation(nameof(_background.Color));
            using var reveal = _window.Surface.Compositor.CreateColorKeyFrameAnimation();
            reveal.Duration = TimeSpan.FromMilliseconds(140);
            reveal.InsertKeyFrame(1, CompositionInk.ColorOf(0));
            _background.StartAnimation(nameof(_background.Color), reveal);
        }
        catch (Exception error)
        {
            _backdrop?.Dispose();
            _backdrop = null;
            _materialAvailable = false;
            _background.Color = Background;
            AppLog.Write("WARN", "系统背景不可用，灵动岛使用默认背景。", error);
        }
    }

    private void HideMaterial()
    {
        if (_backdrop?.Attached != true) return;
        _background.StopAnimation(nameof(_background.Color));
        _background.Color = CompositionInk.ColorOf(DefaultFill);
        _backdrop.Hide();
    }
}
