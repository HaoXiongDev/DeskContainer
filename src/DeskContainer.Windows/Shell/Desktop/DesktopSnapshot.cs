namespace DeskContainer.Windows;

/// <summary>
/// Read-only state of the desktop view plus the items that could be enumerated.
/// </summary>
public sealed class DesktopSnapshot
{
    public required DesktopViewInfo View { get; init; }

    public required IReadOnlyList<DesktopItem> Items { get; init; }

    /// <summary>
    /// Per-item failures encountered while building the snapshot (identity or position).
    /// Enumeration aborts on structural failures and throws instead.
    /// </summary>
    public required IReadOnlyList<DesktopItemFailure> Failures { get; init; }

    public bool AutoArrangeEnabled => View.AutoArrangeEnabled;

    public bool SnapToGridEnabled => View.SnapToGridEnabled;
}

/// <summary>
/// View-level state read from IFolderView and the desktop top-level browser.
/// </summary>
public sealed class DesktopViewInfo
{
    /// <summary>
    /// The 32-bit HWND value returned by IShellWindows::FindWindowSW through its LONG* out
    /// parameter, sign-extended into a long. It is the desktop view window, not the Progman HWND.
    /// </summary>
    public required long DesktopWindowHandle { get; init; }

    /// <summary>Which VARIANT form located the desktop (VT_I4(CSIDL_DESKTOP) or VT_EMPTY).</summary>
    public required string FindWindowStrategy { get; init; }

    /// <summary>True when IFolderView::GetAutoArrange returned S_OK; false for S_FALSE.</summary>
    public required bool AutoArrangeEnabled { get; init; }

    /// <summary>Raw IFolderView::GetAutoArrange HRESULT (S_OK or S_FALSE).</summary>
    public required int AutoArrangeHResult { get; init; }

    /// <summary>True when FWF_SNAPTOGRID is set in IFolderView2::GetCurrentFolderFlags.</summary>
    public bool SnapToGridEnabled { get; init; }

    /// <summary>Horizontal icon spacing in Shell view coordinates; 0 when the read failed.</summary>
    public required int SpacingX { get; init; }

    /// <summary>Vertical icon spacing in Shell view coordinates; 0 when the read failed.</summary>
    public required int SpacingY { get; init; }

    public required int SpacingHResult { get; init; }

    /// <summary>True when SHGetIDListFromObject returned a usable folder PIDL.</summary>
    public required bool FolderIdListAvailable { get; init; }

    /// <summary>Raw SHGetIDListFromObject HRESULT.</summary>
    public required int FolderIdListHResult { get; init; }

    /// <summary>ILGetSize of the folder PIDL; 0 when unavailable. The desktop root can be 2 bytes (empty).</summary>
    public required int FolderIdListSize { get; init; }
}

/// <summary>
/// An item that could not be identified or positioned during enumeration.
/// </summary>
public sealed class DesktopItemFailure
{
    public string? ParsingName { get; init; }

    public required string Operation { get; init; }

    public required int HResult { get; init; }

    public string? Detail { get; init; }
}
