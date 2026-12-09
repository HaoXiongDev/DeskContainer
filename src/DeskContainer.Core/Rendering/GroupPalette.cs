namespace DeskContainer.Core;

// COLORREF values are shared by the desktop renderer and its settings preview.
public readonly record struct GroupPalette(uint Body, uint Header, uint DropHeader, uint Border,
    uint Text, uint SecondaryText, uint AccentText)
{
    public static GroupPalette ForTheme(bool light) => light
        ? new(0xFAF8F5, 0xEFEAE3, 0xF7E4C7, 0xBAB1A8, 0x221C17, 0x362F28, 0x49310D)
        : new(0x34312E, 0x292725, 0x372D20, 0x55504B, 0xF7F5F3, 0xF3EEE7, 0xFFF3DA);
}
