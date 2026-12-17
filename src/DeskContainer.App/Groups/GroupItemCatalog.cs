using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

// The UI thread owns cached icons. Shell reads and icon extraction run on its STA.
internal sealed class GroupItemCatalog(ShellDispatcher shell) : IDisposable
{
    private readonly Dictionary<string, DesktopItemVisual?> _items = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;
    private bool _showShortcutArrow = true;
    private int _iconPixels;
    private IconStyle _style;

    public DesktopItemVisual? Find(string name) => _items.GetValueOrDefault(name);

    public async Task RefreshAtPixelSize(IEnumerable<string> members, bool reload, int iconPixels,
        bool showShortcutArrow = true, IconStyle style = IconStyle.Native)
    {
        var names = members.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _items.Keys.Where(name => !names.Contains(name)).ToArray())
        {
            _items[name]?.Dispose();
            _items.Remove(name);
        }

        bool refreshAll = reload || _style != style || _iconPixels != iconPixels || _showShortcutArrow != showShortcutArrow;
        var pending = names.Where(name => refreshAll || !_items.ContainsKey(name)).ToArray();
        if (pending.Length == 0) return;
        var loaded = await shell.Invoke(() =>
        {
            var relief = style == IconStyle.Native ? null : new IconRelief(iconPixels, style == IconStyle.Material ? 1 : 0.53);
            using var loader = new DesktopShellItem.DesktopIconLoader(relief?.SourceSize ?? iconPixels, showShortcutArrow);
            var result = new Dictionary<string, DesktopItemVisual?>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in pending)
            {
                try { result.Add(name, loader.Load(name)); }
                catch (Exception exception)
                {
                    result.Add(name, null);
                    AppLog.Write("WARN", $"无法加载分组图标：{name}", exception);
                }
                if (relief is not null && result[name] is { } visual)
                {
                    try { relief.Prepare(visual); }
                    catch (Exception error) { AppLog.Write("WARN", $"无法重绘图标，使用原图：{name}", error); }
                }
            }
            return result;
        });

        _style = style;
        _iconPixels = iconPixels;
        _showShortcutArrow = showShortcutArrow;
        foreach (var (name, visual) in loaded)
        {
            if (_disposed) { visual?.Dispose(); continue; }
            Find(name)?.Dispose();
            _items[name] = visual;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var visual in _items.Values) visual?.Dispose();
        _items.Clear();
    }
}
