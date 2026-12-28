using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskContainer.Core;

public sealed class AppSettings
{
    public AppSettings() { }

    public AppSettings(AppSettings source)
    {
        SettingsLanguage = source.SettingsLanguage;
        LaunchAtSignIn = source.LaunchAtSignIn;
        Island = source.ResolveIsland();
        EnableCollapse = source.EnableCollapse;
        CollapseAnimationSpeed = source.CollapseAnimationSpeed;
        GroupSnap = source.GroupSnap;
        NewGroup = source.NewGroup;
        Appearance = source.Appearance;
        Groups = source.Groups;
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SettingsLanguage { get; init; }
    public bool LaunchAtSignIn { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IslandSettings? Island { get; init; }
    public bool EnableCollapse { get; init; } = true;
    public CollapseAnimationSpeed CollapseAnimationSpeed { get; init; } = CollapseAnimationSpeed.Moderate;
    public GroupSnapSettings GroupSnap { get; init; } = new();
    public NewGroupSettings NewGroup { get; init; } = new();
    public GroupAppearanceSettings? Appearance { get; init; }
    public Dictionary<Guid, GroupPreferences> Groups { get; init; } = [];

    public GroupAppearanceSettings ResolveAppearance() =>
        Appearance ?? new() { CornerStyle = NewGroup.CornerStyle };

    public IslandSettings ResolveIsland() => Island ?? IslandSettings.FromLegacyFile(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer", "island.material"));

    public AppSettings WithGroupTitle(Guid groupId, string title) => new(this)
    {
        Appearance = ResolveAppearance(),
        Groups = new Dictionary<Guid, GroupPreferences>(Groups) { [groupId] = new(title) },
    };
}

public enum IslandMaterial { Acrylic, Mica }

public sealed record IslandSettings
{
    public bool Enabled { get; init; }
    public IslandMaterial Material { get; init; }

    public static IslandSettings FromLegacyFile(string path)
    {
        try
        {
            if (File.Exists(path) && File.ReadAllText(path) == "Mica")
                return new() { Material = IslandMaterial.Mica };
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        return new();
    }
}

public enum CollapseAnimationSpeed { Fast, Moderate }

public enum GroupTheme { System, Light, Dark }

public enum IconStyle { Native, Relief, Material }

public sealed class GroupAppearanceSettings
{
    public const int MaximumBackgroundTransparency = 100;
    public const double MaximumTextShadowOpacity = 0.95;
    public const float TextShadowRadiusDip = 2;

    public GroupTheme Theme { get; init; }
    public IconStyle IconStyle { get; init; }
    public GroupCornerStyle CornerStyle { get; init; }
    public int BackgroundTransparency { get; init; }

    public static int GetCornerRadiusDip(GroupCornerStyle style) => style is GroupCornerStyle.Small or GroupCornerStyle.Rounded ? 4 : 0;

    public static int ClampBackgroundTransparency(int value) => Math.Clamp(value, 0, MaximumBackgroundTransparency);

    public static int GetBackgroundAlpha(int transparency) => 255 * (100 - ClampBackgroundTransparency(transparency)) / 100;

    public static int GetTitleBarAlpha(int transparency) =>
        GetBackgroundAlpha(ClampBackgroundTransparency(transparency) - 5);

    public static double GetTextShadowOpacity(int transparency) =>
        MaximumTextShadowOpacity * ClampBackgroundTransparency(transparency) / 100;

    public bool IsLight(Func<bool> isSystemLight) =>
        Theme == GroupTheme.Light || (Theme == GroupTheme.System && isSystemLight());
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
    public List<string>? Members { get; init; }
}

public sealed class GroupSnapSettings
{
    public bool ScreenEdgeEnabled { get; init; } = true;
    public bool KeepScreenGap { get; init; } = true;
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
[JsonSerializable(typeof(CollapseAnimationSpeed))]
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

    public static AppSettings Update(string path, Func<AppSettings, AppSettings> update) =>
        Update(path, update, applyExternalChange: null);

    // The external change returns a rollback action that runs under the same write lock.
    public static AppSettings Update(string path, Func<AppSettings, AppSettings> update,
        Func<AppSettings, AppSettings, Action?>? applyExternalChange)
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
            Validate(updated);
            var rollback = applyExternalChange?.Invoke(current, updated);
            try { Write(path, updated, overwrite: true); }
            catch (Exception error) when (rollback is not null)
            {
                try { rollback(); }
                catch (Exception rollbackError)
                {
                    throw new IOException($"配置写入失败，且无法恢复 Windows 启动项。{error.Message} {rollbackError.Message}",
                        new AggregateException(error, rollbackError));
                }
                throw;
            }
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
                Members = group.Members?.Where(member => !string.IsNullOrWhiteSpace(member)).ToList() ?? [],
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
        if (settings.Island is { } island && !Enum.IsDefined(island.Material))
            throw new InvalidDataException("桌面胶囊背景材质应为 Acrylic 或 Mica。");
        if (!Enum.IsDefined(settings.CollapseAnimationSpeed))
            throw new InvalidDataException("折叠动画速度应为 Fast 或 Moderate。");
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
        if (!Enum.IsDefined(appearance.IconStyle) || !Enum.IsDefined(appearance.Theme) || !Enum.IsDefined(appearance.CornerStyle) ||
            appearance.BackgroundTransparency is < 0 or > 100)
            throw new InvalidDataException("外观设置无效，背景透明度应为 0 至 100%。");
        if (settings.Groups.Any(pair => pair.Key == Guid.Empty || string.IsNullOrWhiteSpace(pair.Value?.Title)))
            throw new InvalidDataException("分组名称不能为空。");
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
