namespace DeskContainer.Windows;

/// <summary>A point-in-time observation of the Explorer desktop icon view in the current session.</summary>
public readonly record struct DesktopIconViewState(
    int SessionId,
    int ExplorerProcessId,
    DateTime ExplorerStartTimeUtc,
    nint ViewWindow,
    nint IconWindow,
    bool ViewVisible,
    bool IconWindowVisible);

public readonly record struct DesktopViewMetrics(int IconSizeDip, double SpacingXDip, double SpacingYDip);
