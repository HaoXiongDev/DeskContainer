namespace DeskContainer.Core.DynamicIsland;

public enum IslandGraphicKind
{
    None,
    Clock,
    MusicNote,
    Notification,
    Volume,
    VolumeMuted,
    Bluetooth,
    Microphone,
    Camera,
    File,
    Folder,
    DropArrow,
    FocusShield,
    Image,
}

public sealed record IslandVisualGraphic(
    IslandGraphicKind Kind,
    uint PrimaryArgb = 0,
    uint SecondaryArgb = 0,
    byte[]? BgraPixels = null,
    int PixelWidth = 0,
    int PixelHeight = 0,
    int Version = 0);

public enum IslandActionStyle
{
    Standard,
    Accent,
    Ghost,
    IconOnly,
}

public sealed record IslandActionButton(
    string ActionId,
    string Label,
    IslandGraphicKind Icon = IslandGraphicKind.None,
    IslandActionStyle Style = IslandActionStyle.Standard,
    bool Enabled = true,
    string? Tooltip = null);

public sealed record IslandSliderModel(
    string SliderId,
    double Value,
    double Minimum,
    double Maximum,
    string? LeftLabel = null,
    string? RightLabel = null,
    bool Interactive = true);

public sealed record IslandListItem(
    string ItemId,
    string Title,
    string? Subtitle = null,
    IslandGraphicKind Icon = IslandGraphicKind.File,
    string? PrimaryActionId = null,
    string? RemoveActionId = null,
    string? DragFilePath = null);

public sealed record IslandCompactPresentation(
    double WidthDip,
    double HeightDip,
    string Title,
    string? Subtitle = null,
    bool ShowAccentPill = false,
    IslandVisualGraphic? Graphic = null,
    bool ShowEqualizer = false,
    bool EqualizerPlaying = false,
    IslandSliderModel? Slider = null,
    bool ShowPrivacyDot = false,
    uint PrivacyDotArgb = 0xFFEF4444u,
    string? BadgeText = null,
    bool CanExpandOnClick = false,
    string? PrimaryClickActionId = null,
    string? CloseActionId = null,
    bool GhostClickThrough = false);

public sealed record IslandExpandedPresentation(
    double WidthDip,
    double HeightDip,
    string Title,
    string? Subtitle = null,
    string? HeaderAppName = null,
    string? HeaderTimestamp = null,
    string? BodyText = null,
    bool BodyExpanded = false,
    bool ShowAccentPill = false,
    IslandVisualGraphic? Graphic = null,
    bool CanCollapse = true,
    IslandSliderModel? Slider = null,
    IReadOnlyList<IslandListItem>? Items = null,
    string? FooterHint = null,
    IReadOnlyList<IslandActionButton>? Actions = null,
    double? CountdownProgress = null);

public sealed record IslandDropPrompt(
    double WidthDip,
    double HeightDip,
    string Title,
    string? Subtitle = null);

public enum IslandInteractionKind
{
    ClickAction,
    SliderChanged,
    ToggleExpand,
    HoverChanged,
    DragOutItem,
}

public sealed record IslandInteraction(
    IslandInteractionKind Kind,
    string? TargetId = null,
    double NumericValue = 0,
    bool BoolValue = false,
    bool IsFinal = true);
