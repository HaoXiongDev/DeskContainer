using System.Text.Json.Serialization;

namespace DeskContainer.Core;

public sealed class DesktopLayout
{
    public const int CurrentSchemaVersion = 2;
    public int SchemaVersion { get; set; } = 1;
    public List<DesktopGroup> Groups { get; set; } = [];
    public List<DesktopIconPlacement> DesktopIcons { get; set; } = [];
}

public sealed record DesktopIconPlacement(string ParsingName, string MonitorId, double X, double Y, DesktopIconIdentity? Identity);

public readonly record struct DesktopIconIdentity(uint Volume, ulong FileIndex);

public sealed class DesktopGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = "新分组";
    public string MonitorId { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Width { get; set; } = 420;
    public double Height { get; set; } = 340;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public GroupCornerStyle CornerStyle { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool MoveShortcutsOnDrop { get; set; }
    public string FolderPath { get; set; } = "";
    public List<string> Members { get; set; } = [];
    public List<MovedGroupItem> MovedItems { get; set; } = [];

    public MovedGroupItem? FindMovedItem(string path) =>
        MovedItems.FirstOrDefault(item => string.Equals(item.CurrentPath, path, StringComparison.OrdinalIgnoreCase));

    public bool IsMovedItem(string path) => FindMovedItem(path) is not null;
}

public enum GroupCornerStyle
{
    Square = 0,
    Small = 1,
    Rounded = 2,
}

public sealed class MovedGroupItem
{
    public string CurrentPath { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public Guid BatchId { get; set; }
    public DateTimeOffset MovedAtUtc { get; set; }
    public FileIdentity? Identity { get; set; }
}

public sealed class FileIdentity
{
    public bool IsDirectory { get; set; }
    public long Length { get; set; }
    public int FileCount { get; set; }
    public int DirectoryCount { get; set; }
    public long LastWriteTimeUtcTicks { get; set; }
    public string Sha256 { get; set; } = "";
    public uint VolumeSerialNumber { get; set; }
    public ulong FileIndex { get; set; }

    /// <summary>Verifies size, entry counts (for folders), and content digest across copies.</summary>
    public bool Matches(FileIdentity? other)
    {
        if (other is null) return false;
        if (IsDirectory != other.IsDirectory || Length != other.Length) return false;
        if (IsDirectory && (FileCount != other.FileCount || DirectoryCount != other.DirectoryCount)) return false;
        return !string.IsNullOrEmpty(Sha256) &&
               string.Equals(Sha256, other.Sha256, StringComparison.OrdinalIgnoreCase);
    }
}

public readonly record struct GridPoint(int X, int Y);

public static class GroupLayout
{
    // The caller supplies all values in one coordinate space.
    public static IReadOnlyList<GridPoint> Arrange(int count, int left, int top, int width, int height, int spacingX, int spacingY)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfLessThan(spacingX, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(spacingY, 1);
        int columns = width / spacingX;
        int rows = height / spacingY;
        if (columns < 1 || rows < 1 || (long)columns * rows < count)
        {
            throw new InvalidOperationException("分组空间不足，请扩大分组后重试。");
        }

        var positions = new GridPoint[count];
        for (int index = 0; index < count; index++)
        {
            positions[index] = new GridPoint(left + index % columns * spacingX, top + index / columns * spacingY);
        }
        return positions;
    }
}
