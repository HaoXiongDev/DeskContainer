namespace DeskContainer.Windows;

/// <summary>
/// Selects which desktop view items a snapshot enumerates.
/// </summary>
public enum DesktopItemScope
{
    /// <summary>Every item currently shown by the desktop view (SVGIO_ALLVIEW).</summary>
    All,

    /// <summary>Only currently selected items (SVGIO_SELECTION).</summary>
    Selected,
}
