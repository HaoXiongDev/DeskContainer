using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace DeskContainer.Windows;

[GeneratedComInterface, Guid("D6DD68D1-86FD-4332-8666-9ABEDEA2D24C")]
internal partial interface IDesktopRawProvider
{
    [PreserveSig] int GetOptions(out int options);
    [PreserveSig] int GetPattern(int pattern, out nint provider);
    [PreserveSig] int GetProperty(int property, out DesktopAutomation.Variant value);
    [PreserveSig] int GetHost(out nint provider);
}

[GeneratedComInterface, Guid("F7063DA8-8359-439C-9297-BBC5299A7D87")]
internal partial interface IDesktopFragment
{
    [PreserveSig] int Navigate(int direction, out nint provider);
    [PreserveSig] int GetRuntimeId(out nint id);
    [PreserveSig] int GetBounds(out DesktopAutomation.Bounds bounds);
    [PreserveSig] int GetEmbeddedRoots(out nint providers);
    [PreserveSig] int SetFocus();
    [PreserveSig] int GetRoot(out nint provider);
}

[GeneratedComInterface, Guid("620CE2A5-AB8F-40A9-86CB-DE3C75599B58")]
internal partial interface IDesktopFragmentRoot
{
    [PreserveSig] int FromPoint(double x, double y, out nint provider);
    [PreserveSig] int GetFocus(out nint provider);
}

[GeneratedComInterface, Guid("54FCB24B-E18E-47A2-B4D3-ECCBE77599A2")]
internal partial interface IDesktopInvoke
{
    [PreserveSig] int Invoke();
}

[GeneratedComInterface, Guid("2ACAD808-B2D4-452D-A407-91FF1AD167B2")]
internal partial interface IDesktopSelectionItem
{
    [PreserveSig] int Select();
    [PreserveSig] int Add();
    [PreserveSig] int Remove();
    [PreserveSig] int GetSelected(out int selected);
    [PreserveSig] int GetContainer(out nint provider);
}

public sealed unsafe partial class DesktopAutomation
{
    private readonly nint _window;
    private readonly Root _root;
    private int _nextId;
    private Icon[] _items = [];

    public DesktopAutomation(nint window)
    {
        _window = window;
        _root = new Root(this);
    }

    public void Update(Icon[] items) => _items = items;

    public Icon CreateIcon(Action open, Action<bool> select, Action remove) =>
        new(this, ++_nextId, open, select, remove);

    public nint GetObject(nuint wParam, nint lParam)
    {
        nint provider = ToNative<IDesktopRawProvider>(_root);
        try { return UiaReturnRawElementProvider(_window, wParam, lParam, provider); }
        finally { Marshal.Release(provider); }
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public nint Pointer;
        [FieldOffset(8)] public int Number;
        [FieldOffset(8)] public short Boolean;

        internal static Variant String(string value) => new() { Type = 8, Pointer = Marshal.StringToBSTR(value) };
        internal static Variant Int(int value) => new() { Type = 3, Number = value };
        internal static Variant Bool(bool value) => new() { Type = 11, Boolean = value ? (short)-1 : (short)0 };
    }

    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Bounds(double X, double Y, double Width, double Height);

    private static nint ToNative<T>(T? provider) where T : class =>
        provider is null ? 0 : (nint)ComInterfaceMarshaller<T>.ConvertToUnmanaged(provider);

    [GeneratedComClass]
    internal sealed partial class Root(DesktopAutomation owner) : IDesktopRawProvider, IDesktopFragment, IDesktopFragmentRoot
    {
        public int GetOptions(out int options) { options = 2; return 0; }
        public int GetPattern(int pattern, out nint provider) { provider = 0; return 0; }
        public int GetProperty(int property, out Variant value)
        {
            value = property switch
            {
                30003 => Variant.Int(50008),
                30005 => Variant.String("桌面图标"),
                30016 or 30017 => Variant.Bool(true),
                _ => default,
            };
            return 0;
        }

        public int GetHost(out nint provider) => UiaHostProviderFromHwnd(owner._window, out provider);
        public int Navigate(int direction, out nint provider)
        {
            provider = ToNative<IDesktopFragment>(direction switch
            {
                3 => owner._items.FirstOrDefault(),
                4 => owner._items.LastOrDefault(),
                _ => null,
            });
            return 0;
        }

        public int GetRuntimeId(out nint id) { id = 0; return 0; }
        public int GetBounds(out Bounds bounds)
        {
            Win32.GetWindowRect(owner._window, out var rect);
            bounds = new(rect.Left, rect.Top, rect.Width, rect.Height);
            return 0;
        }

        public int GetEmbeddedRoots(out nint providers) { providers = 0; return 0; }
        public int SetFocus() => 0;
        public int GetRoot(out nint provider) { provider = ToNative<IDesktopFragmentRoot>(this); return 0; }
        public int FromPoint(double x, double y, out nint provider)
        {
            var point = new Win32.Point((int)x, (int)y);
            var icon = owner._items.LastOrDefault(item => item.Hit(point));
            provider = ToNative<IDesktopFragment>(icon ?? (IDesktopFragment)this);
            return 0;
        }

        public int GetFocus(out nint provider)
        {
            provider = ToNative<IDesktopFragment>(owner._items.FirstOrDefault(item => item.Focused));
            return 0;
        }
    }

    [GeneratedComClass]
    public sealed partial class Icon : IDesktopRawProvider, IDesktopFragment, IDesktopInvoke, IDesktopSelectionItem
    {
        private readonly DesktopAutomation _owner;
        private readonly int _id;
        private readonly Action _open;
        private readonly Action<bool> _select;
        private readonly Action _remove;
        private string _name = "", _help = "";
        private bool _selected;
        private Win32.Rect _bounds;
        internal bool Focused { get; private set; }

        internal Icon(DesktopAutomation owner, int id, Action open, Action<bool> select, Action remove)
        {
            _owner = owner;
            _id = id;
            _open = open;
            _select = select;
            _remove = remove;
        }

        public void Update(string name, string? help, bool selected, bool focused, Win32.Rect bounds)
        {
            _name = name;
            _help = help ?? "";
            _bounds = bounds;
            bool changedSelection = _selected != selected;
            bool acquiredFocus = !Focused && focused;
            _selected = selected;
            Focused = focused;
            if (!changedSelection && !acquiredFocus || UiaClientsAreListening() == 0) return;
            nint provider = ToNative<IDesktopRawProvider>(this);
            try
            {
                if (changedSelection) UiaRaiseAutomationEvent(provider, selected ? 20010 : 20011);
                if (acquiredFocus) UiaRaiseAutomationEvent(provider, 20005);
            }
            finally { Marshal.Release(provider); }
        }

        internal bool Hit(Win32.Point point) => point.X >= _bounds.Left && point.X < _bounds.Right &&
            point.Y >= _bounds.Top && point.Y < _bounds.Bottom;

        int IDesktopRawProvider.GetOptions(out int options) { options = 2; return 0; }

        int IDesktopRawProvider.GetPattern(int pattern, out nint provider)
        {
            provider = pattern switch
            {
                10000 => ToNative<IDesktopInvoke>(this),
                10010 => ToNative<IDesktopSelectionItem>(this),
                _ => 0,
            };
            return 0;
        }

        int IDesktopRawProvider.GetProperty(int property, out Variant value)
        {
            value = property switch
            {
                30003 => Variant.Int(50007),
                30005 => Variant.String(_name),
                30008 => Variant.Bool(Focused),
                30009 or 30010 or 30016 or 30017 => Variant.Bool(true),
                30012 => Variant.String("DesktopIcon"),
                30013 => Variant.String(_help),
                30036 => Variant.Bool(_selected),
                _ => default,
            };
            return 0;
        }

        int IDesktopRawProvider.GetHost(out nint provider) { provider = 0; return 0; }

        int IDesktopFragment.Navigate(int direction, out nint provider)
        {
            var items = _owner._items;
            int i = Array.IndexOf(items, this);
            provider = ToNative<IDesktopFragment>(direction switch
            {
                0 => _owner._root,
                1 when i >= 0 && i + 1 < items.Length => items[i + 1],
                2 when i > 0 => items[i - 1],
                _ => null,
            });
            return 0;
        }

        int IDesktopFragment.GetRuntimeId(out nint id)
        {
            id = SafeArrayCreateVector(3, 0, 2);
            if (id == 0) return unchecked((int)0x8007000E);
            int start = 0, end = 1, append = 3, item = _id;
            int result = SafeArrayPutElement(id, in start, in append);
            if (result >= 0) result = SafeArrayPutElement(id, in end, in item);
            if (result < 0)
            {
                SafeArrayDestroy(id);
                id = 0;
            }
            return result;
        }

        int IDesktopFragment.GetBounds(out Bounds bounds)
        {
            var rect = _bounds;
            bounds = new(rect.Left, rect.Top, rect.Width, rect.Height);
            return 0;
        }

        int IDesktopFragment.GetEmbeddedRoots(out nint providers) { providers = 0; return 0; }
        int IDesktopFragment.SetFocus() => IDesktopSelect(false);
        int IDesktopFragment.GetRoot(out nint provider) { provider = ToNative<IDesktopFragmentRoot>(_owner._root); return 0; }
        int IDesktopInvoke.Invoke() { _open(); return 0; }
        int IDesktopSelectionItem.Select() => IDesktopSelect(false);
        int IDesktopSelectionItem.Add() => IDesktopSelect(true);
        int IDesktopSelectionItem.Remove() { _remove(); return 0; }
        int IDesktopSelectionItem.GetSelected(out int selected) { selected = _selected ? 1 : 0; return 0; }
        int IDesktopSelectionItem.GetContainer(out nint provider) { provider = ToNative<IDesktopRawProvider>(_owner._root); return 0; }

        private int IDesktopSelect(bool add) { _select(add); return 0; }
    }

    [LibraryImport("UIAutomationCore.dll")] private static partial nint UiaReturnRawElementProvider(nint window, nuint wp, nint lp, nint provider);
    [LibraryImport("UIAutomationCore.dll")] private static partial int UiaHostProviderFromHwnd(nint window, out nint provider);
    [LibraryImport("UIAutomationCore.dll")] private static partial int UiaClientsAreListening();
    [LibraryImport("UIAutomationCore.dll")] private static partial int UiaRaiseAutomationEvent(nint provider, int eventId);
    [LibraryImport("oleaut32.dll")] private static partial nint SafeArrayCreateVector(ushort type, int lowerBound, uint count);
    [LibraryImport("oleaut32.dll")] private static partial int SafeArrayPutElement(nint array, in int index, in int value);
    [LibraryImport("oleaut32.dll")] private static partial int SafeArrayDestroy(nint array);
}
