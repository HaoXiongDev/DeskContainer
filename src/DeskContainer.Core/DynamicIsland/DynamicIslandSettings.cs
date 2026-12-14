using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskContainer.Core.DynamicIsland;

public sealed class DynamicIslandSettings
{
    public bool Enabled { get; init; } = true;
    public IslandAvoidanceStrategy AvoidanceStrategy { get; init; } = IslandAvoidanceStrategy.AutoHideGrip;
    public IslandMaterialPreset Material { get; init; } = IslandMaterialPreset.DarkAcrylic;
    public IslandAccentPreset Accent { get; init; } = IslandAccentPreset.Blue;
    public int DwellThresholdMs { get; init; } = 200;
    public double DockOffsetDip { get; init; } = 250;
    public bool QuietInFullscreen { get; init; } = true;
    public bool EnableAltClickThrough { get; init; } = true;
    public bool UseFallbackHotkey { get; init; }
    public List<string> DisabledComponentIds { get; init; } = [];

    public bool IsComponentDisabled(string id) =>
        DisabledComponentIds.Contains(id, StringComparer.OrdinalIgnoreCase);

    public DynamicIslandSettings WithComponentEnabled(string id, bool enabled)
    {
        var next = DisabledComponentIds
            .Where(existing => !string.Equals(existing, id, StringComparison.OrdinalIgnoreCase))
            .ToList();
        if (!enabled)
        {
            next.Add(id);
        }

        return new DynamicIslandSettings
        {
            Enabled = Enabled,
            AvoidanceStrategy = AvoidanceStrategy,
            Material = Material,
            Accent = Accent,
            DwellThresholdMs = DwellThresholdMs,
            DockOffsetDip = DockOffsetDip,
            QuietInFullscreen = QuietInFullscreen,
            EnableAltClickThrough = EnableAltClickThrough,
            UseFallbackHotkey = UseFallbackHotkey,
            DisabledComponentIds = next,
        };
    }

    public DynamicIslandSettings WithDockOffset(double dockOffsetDip) => new()
    {
        Enabled = Enabled,
        AvoidanceStrategy = AvoidanceStrategy,
        Material = Material,
        Accent = Accent,
        DwellThresholdMs = DwellThresholdMs,
        DockOffsetDip = Math.Clamp(dockOffsetDip, -4000, 4000),
        QuietInFullscreen = QuietInFullscreen,
        EnableAltClickThrough = EnableAltClickThrough,
        UseFallbackHotkey = UseFallbackHotkey,
        DisabledComponentIds = [.. DisabledComponentIds],
    };
}

public sealed class DynamicIslandComponentCatalogEntry
{
    public string Id { get; init; } = "";
    public string DisplayName { get; init; } = "";
    public string Description { get; init; } = "";
    public DynamicIslandComponentCategory Category { get; init; }
    public DynamicIslandComponentHealth Health { get; init; }
    public string? HealthReason { get; init; }
    public int DefaultPriority { get; init; }
    public bool SupportsFullscreenSilentQueue { get; init; }
    public bool SupportsDropTarget { get; init; }
}

public sealed class DynamicIslandComponentCatalog
{
    public string HotkeyStatus { get; init; } = "Alt + Space";
    public List<DynamicIslandComponentCatalogEntry> Components { get; init; } = [];
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    PropertyNameCaseInsensitive = true, RespectNullableAnnotations = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(DynamicIslandComponentCatalog))]
internal partial class DynamicIslandCatalogJsonContext : JsonSerializerContext;

public static class DynamicIslandCatalogStore
{
    public const string FileName = "island-components.json";

    public static void Save(string directory, DynamicIslandComponentCatalog catalog)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, FileName);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, catalog, DynamicIslandCatalogJsonContext.Default.DynamicIslandComponentCatalog);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    public static DynamicIslandComponentCatalog Load(string directory)
    {
        string path = Path.Combine(directory, FileName);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return JsonSerializer.Deserialize(stream, DynamicIslandCatalogJsonContext.Default.DynamicIslandComponentCatalog)
                ?? new DynamicIslandComponentCatalog();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or IOException or JsonException or UnauthorizedAccessException)
        {
            return new DynamicIslandComponentCatalog();
        }
    }
}
