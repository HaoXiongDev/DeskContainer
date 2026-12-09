namespace DeskContainer.Core;

public static class DropEffectPolicy
{
    public const uint None = 0;
    public const uint Copy = 1;
    public const uint Move = 2;
    public const uint Link = 4;

    // Report a reference or copy effect. A move effect would let the source remove its item.
    public static uint Effect(uint allowed) => (allowed & Link) != 0 ? Link : allowed & Copy;
}
