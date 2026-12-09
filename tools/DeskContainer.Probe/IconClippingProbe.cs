using System.ComponentModel;
using System.Runtime.InteropServices;
using DeskContainer.Windows;
using Microsoft.Win32.SafeHandles;

namespace DeskContainer.Probe;

internal static unsafe class IconClippingProbe
{
    public const string Switch = "--verify-icon-clipping";

    private const uint Popup = 0x80000000;
    private const uint ListViewList = 0x0003;
    private const uint ListViewSingleSelect = 0x0004;
    private const uint GetItemCount = 0x1004;
    private const uint GetNextItem = 0x100C;
    private const uint GetItemRect = 0x100E;
    private const uint SetItemState = 0x102B;
    private const uint InsertItem = 0x104D;
    private const uint KeyDown = 0x0100;
    private const uint DownArrow = 0x28;
    private const uint ItemText = 0x0001;
    private const uint ItemFocused = 0x0001;
    private const uint ItemSelected = 0x0002;
    private const int FindSelected = 0x0002;
    private const int ComplexRegion = 3;

    public static int Run()
    {
        // Keep the fixture and the region readback in the same physical pixel space.
        nint previous = Win32.SetThreadDpiAwarenessContext((nint)(-4));
        try { return Verify(); }
        finally { if (previous != 0) Win32.SetThreadDpiAwarenessContext(previous); }
    }

    private static int Verify()
    {
        if (!Win32.InitializeListViewControls())
            throw new InvalidOperationException("Could not initialize the test list view control.");

        // The window stays hidden and belongs to the probe. No Shell messages or key input go to Explorer.
        nint window = Win32.CreateWindowEx(0, "SysListView32", "", Popup | ListViewList | ListViewSingleSelect,
            0, 0, 360, 180, 0, 0, Win32.GetModuleHandle(null), 0);
        if (window == 0)
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        try
        {
            Insert(window, 0, "Unmanaged item");
            Insert(window, 1, "Managed item");
            Win32.Rect unmanaged = ReadBounds(window, 0);
            Win32.Rect managed = ReadBounds(window, 1);
            if (Win32.GetWindowRect(window, out var windowBounds) == 0)
                throw new InvalidOperationException("Could not read the test list view bounds.");

            var selection = new ListViewItem { State = ItemFocused | ItemSelected, StateMask = ItemFocused | ItemSelected };
            if (Win32.SendMessage(window, SetItemState, 0, (nint)(&selection)) == 0 || SelectedItem(window) != 0)
                throw new InvalidOperationException("The unmanaged item could not be selected as the fixture baseline.");

            using var readback = new Region(default);
            var screenBounds = new Win32.Rect(windowBounds.Left + managed.Left, windowBounds.Top + managed.Top,
                managed.Width, managed.Height);
            using var proposed = WindowDrawingRegion.Create(window, [screenBounds])
                ?? throw new InvalidOperationException("Could not build the isolated window region.");
            string signature = proposed.Signature();
            if (WindowDrawingRegion.ReadSignature(window) is not null || !proposed.Apply(window) ||
                WindowDrawingRegion.ReadSignature(window) != signature)
                throw new InvalidOperationException("Could not apply the isolated window region.");

            if (Win32.GetWindowRgn(window, readback.Value) != ComplexRegion ||
                ContainsCenter(readback, managed) || !ContainsCenter(readback, unmanaged) ||
                Win32.SendMessage(window, GetItemCount, 0, 0) != 2)
                throw new InvalidOperationException("The region did not clip only the managed item's drawing area.");

            Win32.SendMessage(window, KeyDown, DownArrow, 0);
            if (SelectedItem(window) != 1)
                throw new InvalidOperationException("Down Arrow did not reproduce native selection of the clipped item.");

            if (Win32.SetWindowRgn(window, 0, 0) == 0 || Win32.GetWindowRgn(window, readback.Value) != 0)
                throw new InvalidOperationException("Could not clear the test window region.");

            Console.WriteLine("PASS: the managed item is clipped but remains selectable with Down Arrow; the other item stays in the drawing region.");
            return 0;
        }
        finally { Win32.DestroyWindow(window); }
    }

    private static void Insert(nint window, int index, string text)
    {
        fixed (char* label = text)
        {
            var item = new ListViewItem { Mask = ItemText, Item = index, Text = label };
            if (Win32.SendMessage(window, InsertItem, 0, (nint)(&item)) != index)
                throw new InvalidOperationException("Could not insert a fixture item.");
        }
    }

    private static Win32.Rect ReadBounds(nint window, int index)
    {
        var bounds = new Win32.Rect(); // LVIR_BOUNDS is zero and goes in the left member.
        if (Win32.SendMessage(window, GetItemRect, (nuint)index, (nint)(&bounds)) == 0 || bounds.Width <= 0 || bounds.Height <= 0)
            throw new InvalidOperationException("Could not resolve a fixture item's bounds.");
        return bounds;
    }

    private static bool ContainsCenter(Region region, Win32.Rect bounds) =>
        Win32.PtInRegion(region.Value, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2) != 0;

    private static nint SelectedItem(nint window) => Win32.SendMessage(window, GetNextItem, nuint.MaxValue, FindSelected);

    [StructLayout(LayoutKind.Sequential)]
    private struct ListViewItem
    {
        public uint Mask;
        public int Item;
        public int SubItem;
        public uint State;
        public uint StateMask;
        public char* Text;
        public int TextCapacity;
        public int Image;
        public nint Data;
        public int Indent;
        public int GroupId;
        public uint ColumnCount;
        public uint* Columns;
        public int* ColumnFormats;
        public int Group;
    }

    private sealed class Region : SafeHandleZeroOrMinusOneIsInvalid
    {
        public Region(Win32.Rect bounds) : base(ownsHandle: true)
        {
            SetHandle(Win32.CreateRectRgn(bounds.Left, bounds.Top, bounds.Right, bounds.Bottom));
            if (IsInvalid) throw new InvalidOperationException("Could not allocate a test window region.");
        }

        public nint Value => DangerousGetHandle();

        protected override bool ReleaseHandle() => Win32.DeleteObject(handle) != 0;
    }
}
