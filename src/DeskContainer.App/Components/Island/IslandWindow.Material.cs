using DeskContainer.Windows;

namespace DeskContainer.App.Components;

internal sealed partial class IslandWindow
{
    private static readonly string MaterialFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer", "island.material");
    private bool CanChooseMaterial { get; set; } = SurfaceBackdrop.Available;
    private bool _mica = ReadMaterial();
    private SurfaceBackdrop? _backdrop;

    private static bool ReadMaterial()
    {
        try { return File.Exists(MaterialFile) && File.ReadAllText(MaterialFile) == "Mica"; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
    }

    private void SwitchMaterial()
    {
        HideMaterial();
        _backdrop?.Dispose();
        _backdrop = null;
        _mica = !_mica;
        ShowMaterial();
        DrawPanel();
        if (!CanChooseMaterial) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(MaterialFile)!);
            File.WriteAllText(MaterialFile, _mica ? "Mica" : "Acrylic");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            AppLog.Write("WARN", "无法保存灵动岛材质。", error);
        }
    }

    // ContentIsland backdrops cover the entire host. Only attach once the window
    // region matches the animated geometry, keeping the rest of the desktop clear.
    private void ShowMaterial()
    {
        if (!CanChooseMaterial || _hidden || Form == IslandForm.Sliver || _batch != null) return;
        try
        {
            _backdrop ??= new(_window, _mica);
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
            CanChooseMaterial = false;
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
