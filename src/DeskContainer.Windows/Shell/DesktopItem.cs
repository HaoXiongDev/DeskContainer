namespace DeskContainer.Windows;

/// <summary>
/// One desktop item identity and its position in Shell view coordinates.
/// </summary>
public sealed class DesktopItem
{
    /// <summary>Zero-based order in which the view enumerated the item.</summary>
    public required int Index { get; init; }

    /// <summary>
    /// Shell desktop absolute parsing name (SIGDN_DESKTOPABSOLUTEPARSING). This is the stable
    /// member identity used by move requests; it is normally a file path for file-system items
    /// and a "::{...}" namespace path for virtual items.
    /// </summary>
    public required string ParsingName { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ReadOnlyMemory<byte> DesktopIdList { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public ReadOnlyMemory<byte> AbsoluteIdList { get; init; }

    /// <summary>X in Shell view coordinates, or null when IFolderView::GetItemPosition failed.</summary>
    public int? X { get; init; }

    /// <summary>Y in Shell view coordinates, or null when IFolderView::GetItemPosition failed.</summary>
    public int? Y { get; init; }

    /// <summary>HRESULT of the position read backing <see cref="X"/> and <see cref="Y"/>.</summary>
    public required int PositionHResult { get; init; }

    public bool HasPosition => X.HasValue && Y.HasValue;
}
