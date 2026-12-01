using System.Text.Json;
using System.Text.Json.Serialization;
using DeskContainer.Core;

namespace DeskContainer.App;

internal sealed class AppSettings
{
    public GroupSnapSettings GroupSnap { get; init; } = new();
    public NewGroupSettings NewGroup { get; init; } = new();
}

internal sealed class GroupSnapSettings
{
    public bool Enabled { get; init; } = true;
    public int GapDip { get; init; } = 6;
    public int SnapDistanceDip { get; init; } = 10;
    public int ReleaseDistanceDip { get; init; } = 16;
}

internal sealed class NewGroupSettings
{
    public int WidthDip { get; init; } = 420;
    public int HeightDip { get; init; } = 340;
    public GroupCornerStyle CornerStyle { get; init; } = GroupCornerStyle.Square;
    public bool MoveShortcutsOnDrop { get; init; } = true;
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true, RespectNullableAnnotations = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class AppSettingsJsonContext : JsonSerializerContext;

internal static class AppSettingsStore
{
    public const string FileName = "DeskContainer.config.json";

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

    private static AppSettings Read(string path)
    {
        using var stream = File.OpenRead(path);
        var settings = JsonSerializer.Deserialize(stream, AppSettingsJsonContext.Default.AppSettings)
            ?? throw new InvalidDataException("配置文件应包含一个 JSON 对象。");

        var snap = settings.GroupSnap;
        if (snap.GapDip is < 0 or > 10_000 || snap.SnapDistanceDip is < 0 or > 10_000 ||
            snap.ReleaseDistanceDip < snap.SnapDistanceDip || snap.ReleaseDistanceDip > 10_000)
            throw new InvalidDataException("吸附距离和间距必须处于有效范围，且脱离距离不能小于吸附距离。");

        var group = settings.NewGroup;
        if (group.WidthDip is < 140 or > 10_000 || group.HeightDip is < 100 or > 10_000)
            throw new InvalidDataException("新分组宽度应为 140 至 10000 DIP，高度应为 100 至 10000 DIP。");
        if (!Enum.IsDefined(group.CornerStyle))
            throw new InvalidDataException("边框样式应为 Square、Small 或 Rounded。");

        return settings;
    }

    private static void CreateDefaultFile(string path)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, new AppSettings(), AppSettingsJsonContext.Default.AppSettings);
                stream.Flush(flushToDisk: true);
            }

            try { File.Move(temporary, path); }
            catch (IOException) when (File.Exists(path)) { /* Another instance created the file first. */ }
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
