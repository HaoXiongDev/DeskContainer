using System.Text.Json;
using System.Text.Json.Serialization;
using DeskContainer.Core;

namespace DeskContainer.App;

[JsonSerializable(typeof(DesktopLayout))]
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
internal partial class LayoutJsonContext : JsonSerializerContext;

internal sealed class LayoutStore
{
    private readonly string _path;
    public bool ReadOnly { get; private set; }
    public string? Notice { get; private set; }
    public string DataDirectory => Path.GetDirectoryName(_path)!;
    public LayoutStore(string? directory = null) => _path = Path.Combine(directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer"), "layout.json");

    public DesktopLayout Load()
    {
        if (!File.Exists(_path) && !File.Exists(_path + ".bak")) return new();
        try { return Read(_path); }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            Notice = $"布局读取失败，已尝试备份。{exception.Message}";
            try { return Read(_path + ".bak"); }
            catch (Exception backup) when (backup is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                ReadOnly = true;
                Notice = "布局与备份均无法加载。请检查布局文件后重启。";
                return new();
            }
        }
    }

    private DesktopLayout Read(string path)
    {
        var layout = JsonSerializer.Deserialize(File.ReadAllText(path), LayoutJsonContext.Default.DesktopLayout)
            ?? throw new InvalidDataException("布局为空。");
        if (layout.SchemaVersion > DesktopLayout.CurrentSchemaVersion)
        {
            ReadOnly = true;
            Notice = "布局由更新版本创建，请升级应用。";
            return new();
        }
        if (layout.SchemaVersion < 1 || layout.Groups is null || layout.Groups.Count > 100 || layout.DesktopIcons is null ||
            layout.LooseIconSizeDip is < 16 or > 256 || layout.DisplayMemory is { } memory && !memory.IsValid())
            throw new InvalidDataException("布局版本或分组数量无效。");
        var ids = new HashSet<Guid>();
        var members = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var movedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in layout.Groups)
        {
            if (group is null || !ids.Add(group.Id) || string.IsNullOrWhiteSpace(group.Title) ||
                group.MonitorId is null || group.FolderPath is null ||
                !double.IsFinite(group.X) || !double.IsFinite(group.Y) || !double.IsFinite(group.Width) || !double.IsFinite(group.Height) ||
                Math.Abs(group.X) > 100000 || Math.Abs(group.Y) > 100000 || group.Width < GroupGridLayout.MinimumWidthDip ||
                group.Height < 100 || group.Width > 10000 || group.Height > 10000 ||
                group.Members is null || group.MovedItems is null ||
                group.Members.Any(member => string.IsNullOrWhiteSpace(member) || !members.Add(member)) ||
                group.MovedItems.Any(moved => moved is null || string.IsNullOrWhiteSpace(moved.CurrentPath) ||
                    string.IsNullOrWhiteSpace(moved.OriginalPath) || !movedPaths.Add(moved.CurrentPath) ||
                    !group.Members.Contains(moved.CurrentPath, StringComparer.OrdinalIgnoreCase)))
                throw new InvalidDataException("分组数据无效。");
        }
        var desktopNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!GroupTabs.IsValid(layout, ids)) throw new InvalidDataException("分区标签布局无效。");
        foreach (var icon in layout.DesktopIcons)
        {
            if (icon is null || string.IsNullOrWhiteSpace(icon.ParsingName) || !desktopNames.Add(icon.ParsingName) ||
                string.IsNullOrWhiteSpace(icon.MonitorId) || !double.IsFinite(icon.X) || !double.IsFinite(icon.Y) ||
                Math.Abs(icon.X) > 100000 || Math.Abs(icon.Y) > 100000)
                throw new InvalidDataException("桌面图标布局数据无效。");
        }
        return layout;
    }

    public static byte[] SerializeBytes(DesktopLayout layout)
    {
        // Older readers reject widths below 140 DIP and would silently restore a stale backup.
        if (layout.SchemaVersion <= DesktopLayout.DisplayMemorySchemaVersion &&
            (layout.Groups.Any(group => group.Width < 140) ||
             layout.DisplayMemory?.Profiles.Any(profile => profile.Groups.Values.Any(bounds => bounds.Width < 140)) == true))
            layout.SchemaVersion = DesktopLayout.CurrentSchemaVersion;
        return JsonSerializer.SerializeToUtf8Bytes(layout, LayoutJsonContext.Default.DesktopLayout);
    }

    public void Save(DesktopLayout layout) => SaveBytes(SerializeBytes(layout));

    internal void SaveBytesWithRetry(byte[] utf8Json)
    {
        for (int attempt = 0; ; attempt++)
        {
            try { SaveBytes(utf8Json); return; }
            catch (IOException) when (attempt < 3) { Thread.Sleep(100 << attempt); }
        }
    }

    public void SaveBytes(byte[] utf8Json)
    {
        if (ReadOnly) throw new InvalidOperationException(Notice);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(utf8Json);
                stream.Flush(true);
            }
            // Validate before replacing the last valid backup, especially after backup recovery.
            bool valid = false;
            if (File.Exists(_path))
            {
                try { Read(_path); valid = !ReadOnly; }
                catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException) { }
                if (ReadOnly) throw new InvalidOperationException(Notice);
                File.Replace(temporary, _path, valid ? _path + ".bak" : null);
            }
            else File.Move(temporary, _path);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }

    public static DesktopLayout Copy(DesktopLayout layout) => JsonSerializer.Deserialize(
        JsonSerializer.Serialize(layout, LayoutJsonContext.Default.DesktopLayout), LayoutJsonContext.Default.DesktopLayout)!;
}
