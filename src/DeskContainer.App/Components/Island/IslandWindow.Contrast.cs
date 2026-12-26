using DeskContainer.Windows;

namespace DeskContainer.App.Components;

internal sealed partial class IslandWindow
{
    private bool? _darkInk;
    private bool _sampling;
    private bool DarkInk => _darkInk ?? _light;
    private bool CanSample => !_disposed && !_hidden && Form == IslandForm.Sliver &&
        _batch is null && !_interaction.Dwelling;

    // Keep the previous polarity in the midtone band to avoid flicker when content scrolls.
    internal static bool UseDarkInk(int luma, bool? previous) =>
        luma >= 144 || (luma > 112 && (previous ?? luma >= 128));

    private async Task UpdateContrastAsync()
    {
        if (!CanSample || _sampling) return;
        _sampling = true;
        try
        {
            var r = Shell;
            int x = _x + r.Left, y = _y + r.Bottom;
            // The first row below the sliver is outside its window region, avoiding feedback.
            int? luma = await Task.Run(() => DesktopLuma.ReadRow(x, y, r.Width));
            if (!CanSample || luma is null || x != _x + Shell.Left || y != _y + Shell.Bottom ||
                r.Width != Shell.Width) return;

            bool wasDark = DarkInk;
            _darkInk = UseDarkInk(luma.Value, _darkInk);
            if (DarkInk != wasDark) AnimateColors(false, 200);
        }
        catch (Exception error) { AppLog.WindowProcedureFailed(error); }
        finally { _sampling = false; }
    }
}
