namespace DeskContainer.Windows;

/// <summary>
/// Result of one MoveItems call. The batch HRESULT is preserved even when individual items were
/// already moved by Explorer before the failure; per-item readback is always attempted.
/// </summary>
public sealed class DesktopMoveResult
{
    /// <summary>True when IFolderView::GetAutoArrange returned S_OK before submission.</summary>
    public required bool AutoArrangeEnabled { get; init; }

    public required int AutoArrangeHResult { get; init; }

    /// <summary>
    /// HRESULT of SelectAndPositionItems(SVSI_POSITIONITEM). Null when nothing was submitted
    /// (auto-arrange blocked, no item resolved, or no original position could be read).
    /// </summary>
    public int? SubmitHResult { get; init; }

    public bool Submitted => SubmitHResult.HasValue;

    public required DesktopMoveBlockReason BlockReason { get; init; }

    /// <summary>Human-readable explanation when <see cref="BlockReason"/> is not None.</summary>
    public string? BlockDetail { get; init; }

    public required IReadOnlyList<DesktopMoveItemResult> Items { get; init; }
}

/// <summary>
/// Why no batch was submitted.
/// </summary>
public enum DesktopMoveBlockReason
{
    None,

    /// <summary>Auto-arrange is on; Explorer owns item placement, so no positions were sent.</summary>
    AutoArrangeEnabled,
}

/// <summary>
/// One item's requested, original, and read-back position.
/// </summary>
public sealed class DesktopMoveItemResult
{
    public required string ParsingName { get; init; }

    public required int RequestedX { get; init; }

    public required int RequestedY { get; init; }

    /// <summary>Position before the write, or null when it could not be read.</summary>
    public int? OriginalX { get; init; }

    public int? OriginalY { get; init; }

    /// <summary>HRESULT of the original-position read backing the Original fields.</summary>
    public int? OriginalPositionHResult { get; init; }

    /// <summary>
    /// Settled position read back after the batch. MoveItems polls briefly because Explorer's
    /// grid/clamp adjustment can happen after SelectAndPositionItems returns. Null when readback
    /// failed or was skipped. A live preview with waitForSettledPositions=false returns the
    /// immediate sample and requires a final settled move before persisting the layout.
    /// </summary>
    public int? ActualX { get; init; }

    public int? ActualY { get; init; }

    /// <summary>HRESULT of the read-back GetItemPosition call.</summary>
    public int? ReadBackHResult { get; init; }

    public required DesktopMoveItemStatus Status { get; init; }

    public string? Detail { get; init; }

    /// <summary>True when the read-back position exactly equals the request.</summary>
    public bool ReachedRequestedPosition =>
        ActualX == RequestedX && ActualY == RequestedY;
}

/// <summary>
/// Per-item outcome. Status is derived from the read-back position, not just from the batch
/// HRESULT, because Explorer can move some icons before returning a failure.
/// </summary>
public enum DesktopMoveItemStatus
{
    /// <summary>Read-back succeeded and equals the requested position.</summary>
    Moved,

    /// <summary>Read-back succeeded but differs from both the request and the original position.</summary>
    MovedToDifferentPosition,

    /// <summary>Read-back succeeded and still equals the original position.</summary>
    NotMoved,

    /// <summary>The parsing name is not present in the current desktop view.</summary>
    Missing,

    /// <summary>Auto-arrange is on; the item was not submitted.</summary>
    AutoArrangeBlocked,

    /// <summary>The original position could not be read, so the item was not submitted.</summary>
    OriginalPositionUnavailable,

    /// <summary>The position after submission could not be read.</summary>
    ReadBackFailed,
}
