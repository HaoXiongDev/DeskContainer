using System.Runtime.InteropServices;

namespace DeskContainer.Windows.Interop;

/// <summary>
/// x64 VARIANT layout: VARTYPE at offset 0, 6 reserved bytes, then a 16-byte union at offset 8
/// (total size 24). Only VT_EMPTY and VT_I4 are produced here.
/// </summary>
[StructLayout(LayoutKind.Explicit, Size = 24)]
internal struct Variant
{
    public const ushort VT_EMPTY = 0;
    public const ushort VT_I4 = 3;

    [FieldOffset(0)]
    public ushort Vt;

    [FieldOffset(8)]
    public int Int32Value;

    public static Variant Empty => default;

    public static Variant FromInt32(int value) => new() { Vt = VT_I4, Int32Value = value };
}
