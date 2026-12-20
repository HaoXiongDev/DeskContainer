using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

[GeneratedComInterface]
[Guid("4657278B-411B-11D2-839A-00C04FD918D0")]
internal partial interface IShellDropImageHelper
{
    [PreserveSig] int DragEnter(nint window, nint data, in Win32.Point point, uint effect);
    [PreserveSig] int DragLeave();
    [PreserveSig] int DragOver(in Win32.Point point, uint effect);
    [PreserveSig] int Drop(nint data, in Win32.Point point, uint effect);
    [PreserveSig] int Show(int show);
}

[GeneratedComInterface]
[Guid("83E07D0D-0C5F-4163-BF1A-60B274051E40")]
internal partial interface IShellDragSourceHelper2
{
    [PreserveSig] int InitializeFromBitmap(in ShellDragImage.BitmapDragImage image, nint data);
    [PreserveSig] int InitializeFromWindow(nint window, in Win32.Point point, nint data);
    [PreserveSig] int SetFlags(uint flags);
}

public sealed unsafe partial class ShellDragImage : IDisposable
{
    private static readonly Guid HelperClass = new("4657278A-411B-11D2-839A-00C04FD918D0");
    private readonly Action<Exception> _reportFailure;
    private IShellDropImageHelper? _target;
    private bool _entered, _unavailable;

    internal ShellDragImage(Action<Exception> reportFailure) => _reportFailure = reportFailure;

    [StructLayout(LayoutKind.Sequential)]
    internal struct BitmapDragImage
    {
        public Win32.Point Size, Hotspot;
        public nint Bitmap;
        public uint ColorKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        public uint Size;
        public int Width, Height;
        public ushort Planes, BitsPerPixel;
        public uint Compression, ImageSize;
        public int XPelsPerMeter, YPelsPerMeter;
        public uint ColorsUsed, ColorsImportant;
    }

    public static void WarmUp()
    {
        using var canvas = new CompositionCanvas();
        canvas.Draw(1, 1, _ => { });
        _ = canvas.CopyPixels();

        IShellDragSourceHelper2? sourceHelper = null;
        IShellDropImageHelper? dropHelper = null;
        try
        {
            sourceHelper = CreateHelper<IShellDragSourceHelper2>();
            dropHelper = CreateHelper<IShellDropImageHelper>();
        }
        finally
        {
            ComRelease.FinalRelease(dropHelper);
            ComRelease.FinalRelease(sourceHelper);
        }
    }

    public static void InitializeSource(nint data, Win32.Rect artwork, Win32.Point originalPointer,
        Action<CompositionInk, Win32.Point> paint)
    {
        if (artwork.Width <= 0 || artwork.Height <= 0) return;
        int left = Math.Min(artwork.Left, originalPointer.X);
        int top = Math.Min(artwork.Top, originalPointer.Y);
        int width = Math.Max(artwork.Right, originalPointer.X + 1) - left;
        int height = Math.Max(artwork.Bottom, originalPointer.Y + 1) - top;
        using var canvas = new CompositionCanvas();
        canvas.Draw(width, height, ink => paint(ink, new(left, top)));
        var header = new BitmapInfoHeader
        {
            Size = (uint)sizeof(BitmapInfoHeader), Width = width, Height = -height, Planes = 1, BitsPerPixel = 32,
        };
        nint bitmap = CreateDibSection(0, in header, 0, out nint pixels, 0, 0);
        if (bitmap == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        IShellDragSourceHelper2? helper = null;
        try
        {
            // The Shell applies premultiplication when it makes the drag image.
            var source = canvas.CopyPixels();
            var target = new Span<byte>((void*)pixels, source.Length);
            source.CopyTo(target);
            for (int i = 0; i < target.Length; i += 4)
            {
                int alpha = target[i + 3];
                if (alpha is 0 or 255) continue;
                for (int channel = 0; channel < 3; channel++)
                    target[i + channel] = (byte)Math.Min(255, (target[i + channel] * 255 + alpha / 2) / alpha);
            }
            helper = CreateHelper<IShellDragSourceHelper2>();
            Marshal.ThrowExceptionForHR(helper.SetFlags(1)); // DSH_ALLOWDROPDESCRIPTIONTEXT
            var image = new BitmapDragImage
            {
                Size = new(width, height), Hotspot = new(originalPointer.X - left, originalPointer.Y - top),
                Bitmap = bitmap, ColorKey = uint.MaxValue,
            };
            Marshal.ThrowExceptionForHR(helper.InitializeFromBitmap(in image, data));
            bitmap = 0; // The Shell takes ownership on success.
            ShellDropDescription.EnableDragText(data);
        }
        finally
        {
            ComRelease.FinalRelease(helper);
            if (bitmap != 0) Win32.DeleteObject(bitmap);
        }
    }

    internal void Enter(nint window, nint data, Win32.Point point, uint effect)
    {
        if (_unavailable) return;
        try { _target ??= CreateHelper<IShellDropImageHelper>(); }
        catch (COMException error)
        {
            _unavailable = true;
            _reportFailure(error);
            return;
        }
        _entered = _target.DragEnter(window, data, in point, effect) == 0;
        if (_entered) ShellDropDescription.RefreshDragWindow(data);
    }

    internal void Over(Win32.Point point, uint effect)
    {
        if (_entered) _target!.DragOver(in point, effect);
    }

    internal void Update(nint window, nint data, Win32.Point point, uint effect)
    {
        if (_entered)
        {
            Over(point, effect);
            if (data != 0) ShellDropDescription.RefreshDragWindow(data);
        }
        else if (data != 0) Enter(window, data, point, effect);
    }

    internal void Drop(nint data, Win32.Point point, uint effect)
    {
        if (!_entered) return;
        _entered = false;
        _target!.Drop(data, in point, effect);
    }

    internal void Leave()
    {
        if (!_entered) return;
        _entered = false;
        _target!.DragLeave();
    }

    private static T CreateHelper<T>() where T : class
    {
        var id = typeof(T).GUID;
        int result = NativeMethods.CoCreateInstance(in HelperClass, 0, 1, in id, out nint pointer);
        try
        {
            Marshal.ThrowExceptionForHR(result);
            return UniqueComInterfaceMarshaller<T>.ConvertToManaged((void*)pointer)!;
        }
        finally { ComVtbl.Release(pointer); }
    }

    public void Dispose()
    {
        Leave();
        ComRelease.FinalRelease(_target);
        _target = null;
    }

    [LibraryImport("gdi32.dll", EntryPoint = "CreateDIBSection", SetLastError = true)]
    private static partial nint CreateDibSection(nint dc, in BitmapInfoHeader header, uint usage, out nint bits, nint section, uint offset);
}
