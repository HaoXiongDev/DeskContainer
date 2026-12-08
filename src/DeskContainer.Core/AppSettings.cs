using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskContainer.Core;

public sealed class AppSettings
{
    public GroupSnapSettings GroupSnap { get; init; } = new();
    public NewGroupSettings NewGroup { get; init; } = new();
    public GroupAppearanceSettings? Appearance { get; init; }
    public DockSettings Dock { get; init; } = new();
    public Dictionary<Guid, GroupPreferences> Groups { get; init; } = [];

    public GroupAppearanceSettings ResolveAppearance() =>
        Appearance ?? new() { CornerStyle = NewGroup.CornerStyle };
}

public enum GroupTheme { System, Light, Dark }

public sealed class GroupAppearanceSettings
{
    public const int MaximumBackgroundTransparency = 100;
    public const double MaximumTextShadowOpacity = 0.95;
    public const float TextShadowRadiusDip = 2;
    public const uint TransparencyPreviewMessage = 0x8006;

    public GroupTheme Theme { get; init; }
    public GroupCornerStyle CornerStyle { get; init; }
    public int BackgroundTransparency { get; init; }

    public static int ClampBackgroundTransparency(int value) => Math.Clamp(value, 0, MaximumBackgroundTransparency);

    public static int GetBackgroundAlpha(int transparency) => 255 * (100 - ClampBackgroundTransparency(transparency)) / 100;

    public static double GetTextShadowOpacity(int transparency) =>
        MaximumTextShadowOpacity * ClampBackgroundTransparency(transparency) / 100;

    public static bool IsSystemLight() => OperatingSystem.IsWindows() &&
        Microsoft.Win32.Registry.GetValue(
            @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
            "AppsUseLightTheme", 1) is not 0;

    public bool IsLight() => Theme == GroupTheme.Light || (Theme == GroupTheme.System && IsSystemLight());
}

public sealed record GroupPreferences(string Title);

internal sealed class SettingsLayout
{
    public int SchemaVersion { get; init; } = 1;
    public List<SettingsGroupEntry> Groups { get; init; } = [];
}

internal sealed class SettingsGroupEntry
{
    public Guid Id { get; init; }
    public string Title { get; init; } = "";
}

public sealed class GroupSnapSettings
{
    public bool Enabled { get; init; } = true;
    public bool GlowEnabled { get; init; } = true;
    public int GapDip { get; init; } = 6;
    public int SnapDistanceDip { get; init; } = 10;
    public int ReleaseDistanceDip { get; init; } = 16;
}

public sealed class NewGroupSettings
{
    public int WidthDip { get; init; } = 420;
    public int HeightDip { get; init; } = 340;
    public GroupCornerStyle CornerStyle { get; init; } = GroupCornerStyle.Square;
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true, RespectNullableAnnotations = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
[JsonSerializable(typeof(SettingsLayout))]
internal partial class AppSettingsJsonContext : JsonSerializerContext;

public static class AppSettingsStore
{
    public const string FileName = "DeskContainer.config.json";
    private const string WriteLockName = @"Local\DeskContainer.AppSettings";

    public static AppSettings LoadOrCreate(string directory, out string? notice)
    {
        string path = Path.Combine(directory, FileName);
        notice = null;
        try
        {
            try { return Read(path); }
            catch (FileNotFoundException)
            {
                CreateDefaultFile(path);
                return Read(path);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
        {
            notice = $"无法加载 {FileName}，本次使用默认配置。{exception.Message}";
            return new AppSettings();
        }
    }

    public static void Save(string path, AppSettings settings)
    {
        Validate(settings);
        Write(path, settings, overwrite: true);
    }

    public static AppSettings Update(string path, Func<AppSettings, AppSettings> update)
    {
        using var gate = new Mutex(false, WriteLockName);
        bool acquired;
        try { acquired = gate.WaitOne(TimeSpan.FromSeconds(2)); }
        catch (AbandonedMutexException) { acquired = true; }
        if (!acquired) throw new IOException("无法保存配置，另一个设置操作尚未完成。");
        try
        {
            AppSettings current;
            try { current = Read(path); }
            catch (FileNotFoundException) { current = new AppSettings(); }
            catch (JsonException error) { throw new InvalidDataException("无法读取现有配置。", error); }
            var updated = update(current);
            Save(path, updated);
            return updated;
        }
        finally { gate.ReleaseMutex(); }
    }

    public static IReadOnlyList<DesktopGroup> ReadGroups(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var layout = JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.SettingsLayout);
            if (layout is null || layout.SchemaVersion is < 1 or > DesktopLayout.CurrentSchemaVersion)
                throw new InvalidDataException("此版本无法编辑该布局。");
            return layout.Groups.Where(group => group is not null && group.Id != Guid.Empty && !string.IsNullOrWhiteSpace(group.Title))
                .DistinctBy(group => group.Id).Select(group => new DesktopGroup
            {
                Id = group.Id,
                Title = group.Title,
            }).ToArray();
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (Exception error) when (error is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            throw new InvalidDataException("无法读取分组布局。", error);
        }
    }

    private static AppSettings Read(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var settings = JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.AppSettings)
            ?? throw new InvalidDataException("配置文件应包含一个 JSON 对象。");

        Validate(settings);
        return settings;
    }

    private static void Validate(AppSettings settings)
    {
        var snap = settings.GroupSnap;
        if (snap.GapDip is < 0 or > 10_000 || snap.SnapDistanceDip is < 0 or > 10_000 ||
            snap.ReleaseDistanceDip < snap.SnapDistanceDip || snap.ReleaseDistanceDip > 10_000)
            throw new InvalidDataException("吸附距离和间距必须处于有效范围，且脱离距离不能小于吸附距离。");

        var group = settings.NewGroup;
        if (group.WidthDip is < 140 or > 10_000 || group.HeightDip is < 100 or > 10_000)
            throw new InvalidDataException("新分组宽度应为 140 至 10000 DIP，高度应为 100 至 10000 DIP。");
        if (!Enum.IsDefined(group.CornerStyle))
            throw new InvalidDataException("边框样式应为 Square、Small 或 Rounded。");
        var appearance = settings.ResolveAppearance();
        if (!Enum.IsDefined(appearance.Theme) || !Enum.IsDefined(appearance.CornerStyle) ||
            appearance.BackgroundTransparency is < 0 or > 100)
            throw new InvalidDataException("外观设置无效，背景透明度应为 0 至 100%。");
        if (settings.Groups.Any(pair => pair.Key == Guid.Empty || string.IsNullOrWhiteSpace(pair.Value?.Title)))
            throw new InvalidDataException("分组名称不能为空。");
        if (settings.Dock.Items is { } items && (items.Count > DockSettings.MaximumItems ||
                items.Any(item => item is null || !Enum.IsDefined(item.Kind) ||
                    (item.Kind == DockItemKind.ShellItem && string.IsNullOrWhiteSpace(item.Target)))))
            throw new InvalidDataException("Dock 项目配置无效。");
    }

    private static void CreateDefaultFile(string path)
    {
        try { Write(path, new AppSettings(), overwrite: false); }
        catch (IOException) when (File.Exists(path)) { /* Another instance created the file first. */ }
    }

    private static void Write(string path, AppSettings settings, bool overwrite)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, AppSettingsJsonContext.Default.AppSettings);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, path, overwrite);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
