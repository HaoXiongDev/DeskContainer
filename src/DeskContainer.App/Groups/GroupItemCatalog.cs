using DeskContainer.Windows;

namespace DeskContainer.App;

// The UI thread owns cached icons. Shell reads and icon extraction run on its STA.
internal sealed class GroupItemCatalog(ShellDispatcher shell) : IDisposable
{
    private readonly Dictionary<string, DesktopItemVisual?> _items = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;
    private bool _showShortcutArrow = true;

    public DesktopItemVisual? Find(string name) => _items.GetValueOrDefault(name);

    public Task Refresh(IEnumerable<string> members, bool reload, double iconSizeDip, bool showShortcutArrow) =>
        Refresh(members, reload, showShortcutArrow, name => DesktopShellItem.LoadVisual(name, iconSizeDip, showShortcutArrow));

    public Task RefreshAtPixelSize(IEnumerable<string> members, bool reload, int iconPixels) =>
        Refresh(members, reload, showShortcutArrow: false, DesktopShellItem.LoadVisual, iconPixels);

    private async Task Refresh(IEnumerable<string> members, bool reload, bool showShortcutArrow, Func<string, DesktopItemVisual> load,
        int? iconPixels = null)
    {
        var names = members.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in _items.Keys.Where(name => !names.Contains(name)).ToArray())
        {
            _items[name]?.Dispose();
            _items.Remove(name);
        }

        var pending = names.Where(name => reload || _showShortcutArrow != showShortcutArrow || !_items.ContainsKey(name)).ToArray();
        if (pending.Length == 0) return;
        var loaded = await shell.Invoke(() =>
        {
            using var loader = iconPixels is int pixels ? new DesktopShellItem.DesktopIconLoader(pixels, showShortcutArrow) : null;
            var result = new Dictionary<string, DesktopItemVisual?>(StringComparer.OrdinalIgnoreCase);
            foreach (string name in pending)
            {
                try { result.Add(name, loader is null ? load(name) : loader.Load(name)); }
                catch (Exception exception)
                {
                    result.Add(name, null);
                    AppLog.Write("WARN", $"无法加载分组图标：{name}", exception);
                }
            }
            return result;
        });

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
