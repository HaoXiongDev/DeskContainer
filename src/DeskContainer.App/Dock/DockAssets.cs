using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class DockAssets(ShellDispatcher shell) : IDisposable
{
    private readonly Dictionary<DockItemKind, DesktopItemVisual> _systemIcons = [];
    private readonly Dictionary<string, DesktopItemVisual> _pinned = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;

    public static string? GetTarget(DockItem item) => item.Kind switch
    {
        DockItemKind.Explorer => "::{20D04FE0-3AEA-1069-A2D8-08002B30309D}",
        DockItemKind.Applications => "shell:AppsFolder",
        DockItemKind.Documents => Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        DockItemKind.Pictures => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        DockItemKind.ShellItem => item.Target,
        _ => null,
    };

    public static string GetName(DockItem item) => item.Kind switch
    {
        DockItemKind.Explorer => "资源管理器",
        DockItemKind.Settings => "Windows 设置",
        DockItemKind.Applications => "所有应用",
        DockItemKind.Documents => "文档",
        DockItemKind.Pictures => "图片",
        _ => Path.GetFileName(item.Target?.TrimEnd('\\')) is { Length: > 0 } name ? name : item.Target ?? "",
    };

    public DesktopItemVisual? Find(DockItem item) => item.Kind == DockItemKind.ShellItem
        ? _pinned.GetValueOrDefault(item.Target!) : GetSystemIcon(item.Kind);

    private DesktopItemVisual GetSystemIcon(DockItemKind kind)
    {
        if (_systemIcons.TryGetValue(kind, out var existing)) return existing;
        string asset = kind switch
        {
            DockItemKind.Explorer => "ic_fluent_document_folder_24_color",
            DockItemKind.Settings => "ic_fluent_settings_48_color",
            DockItemKind.Applications => "ic_fluent_apps_48_color",
            DockItemKind.Documents => "ic_fluent_document_text_48_color",
            DockItemKind.Pictures => "ic_fluent_image_48_color",
            _ => throw new ArgumentOutOfRangeException(nameof(kind)),
        };
        return _systemIcons[kind] = DockPlatform.LoadIcon(
            Path.Combine(AppContext.BaseDirectory, "resources", "dock", asset + ".ico"), GetName(new(kind)));
    }

    public async Task Refresh(IReadOnlyList<DockItem> items, Func<string, bool> isPinned)
    {
        var paths = items.Where(item => item.Kind == DockItemKind.ShellItem).Select(item => item.Target!)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var old in _pinned.Keys.Where(path => !isPinned(path)).ToArray())
        {
            _pinned[old].Dispose();
            _pinned.Remove(old);
        }
        var missing = paths.Where(path => !_pinned.ContainsKey(path)).ToArray();
        if (missing.Length == 0) return;
        var loaded = await shell.Invoke(() =>
        {
            var icons = new Dictionary<string, DesktopItemVisual>(StringComparer.OrdinalIgnoreCase);
            foreach (string path in missing)
            {
                if (TryLoad(path) is { } icon) icons.Add(path, icon);
            }
            return icons;
        });
        foreach (var (path, icon) in loaded)
        {
            if (_disposed || !isPinned(path) || !_pinned.TryAdd(path, icon)) icon.Dispose();
        }
    }

    public Task<(string Path, DesktopItemVisual Visual)[]> Preview(string path) => shell.Invoke(() =>
    {
        var preview = new List<(string, DesktopItemVisual)>();
        try
        {
            if (!Directory.Exists(path)) return preview.ToArray();
            foreach (string child in Directory.EnumerateFileSystemEntries(path, "*", new EnumerationOptions()).Take(6))
            {
                if (TryLoad(child) is { } icon) preview.Add((child, icon));
            }
            return preview.ToArray();
        }
        catch
        {
            foreach (var (_, icon) in preview) icon.Dispose();
            throw;
        }
    });

    public Task<bool> IsFolder(string path) => shell.Invoke(() => Directory.Exists(path));

    public Task Invoke(DockItem item) => shell.Invoke(() =>
    {
        if (item.Kind == DockItemKind.Settings) DockPlatform.OpenSettingsUri();
        else if (GetTarget(item) is { Length: > 0 } target) DesktopShellItem.Invoke(target, 0, properties: false);
        else throw new InvalidOperationException("找不到 Dock 项目的目标。");
        return true;
    });

    private static DesktopItemVisual? TryLoad(string path)
    {
        try { return DesktopShellItem.LoadVisual(path, 96); }
        catch (Exception error) when (error is DesktopShellException or InvalidOperationException)
        {
            AppLog.Write("WARN", "无法读取 Dock 项目的 Shell 图标。", error);
            return null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        foreach (var icon in _systemIcons.Values) icon.Dispose();
        foreach (var icon in _pinned.Values) icon.Dispose();
        _systemIcons.Clear();
        _pinned.Clear();
    }
}
