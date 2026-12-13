using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

internal static unsafe class WicIcons
{
    private static readonly Guid Factory = new("EC5EC8A9-C395-4314-9C77-54D7A935FF70");
    private static readonly Guid FactoryClass = new("CACAF262-9370-4615-A13B-9F5539DA4C0A");
    private static readonly Guid Bgra = new("6FDDC324-4E03-4BFE-B185-3D77768DC90F");
    private static readonly Guid Pbgra = new("6FDDC324-4E03-4BFE-B185-3D77768DC910");
    [ThreadStatic]
    private static nint _threadFactory;

    internal static nint GetThreadFactory()
    {
        if (_threadFactory == 0) _threadFactory = CreateFactory();
        return _threadFactory;
    }

    internal static nint CreateFactory()
    {
        Marshal.ThrowExceptionForHR(NativeMethods.CoCreateInstance(in FactoryClass, 0, 1, in Factory, out nint factory));
        return factory;
    }

    // The caller owns the returned IWICBitmapSource reference.
    internal static nint OpenPremultiplied(nint factory, nint icon) => OpenWithFormat(factory, icon, Pbgra);

    private static nint OpenWithFormat(nint factory, nint icon, Guid format)
    {
        nint source = 0, converter = 0;
        try
        {
            nint* table = *(nint**)factory;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)table[22])
                (factory, icon, &source)); // IWICImagingFactory::CreateBitmapFromHICON
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint*, int>)table[10])
                (factory, &converter)); // IWICImagingFactory::CreateFormatConverter
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, Guid*, int, nint, double, int, int>)
                (*(nint**)converter)[8])(converter, source, &format, 0, 0, 0, 0));
            nint result = converter;
            converter = 0;
            return result;
        }
        finally
        {
            ComVtbl.Release(converter);
            ComVtbl.Release(source);
        }
    }

    internal static void WriteStraightAlpha(nint factory, nint icon, uint width, uint height, uint stride, uint bytes, nint destination)
    {
        nint source = OpenWithFormat(factory, icon, Bgra), scaler = 0;
        try
        {
            nint* table = *(nint**)source;
            uint sourceWidth, sourceHeight;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)table[3])
                (source, &sourceWidth, &sourceHeight));
            nint bitmap = source;
            if (sourceWidth != width || sourceHeight != height)
            {
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint*, int>)(*(nint**)factory)[11])
                    (factory, &scaler)); // IWICImagingFactory::CreateBitmapScaler
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, int, int>)(*(nint**)scaler)[8])
                    (scaler, source, width, height, 3)); // WICBitmapInterpolationModeFant
                bitmap = scaler;
            }
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, nint, int>)(*(nint**)bitmap)[7])
                (bitmap, 0, stride, bytes, destination)); // IWICBitmapSource::CopyPixels
        }
        finally
        {
            ComVtbl.Release(scaler);
            ComVtbl.Release(source);
        }
    }

    internal static bool IsFullArtwork(nint factory, nint icon, int size, Span<uint> pixels)
    {
        nint source = OpenPremultiplied(factory, icon);
        try
        {
            nint* table = *(nint**)source;
            uint width, height;
            Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, uint*, uint*, int>)table[3])(source, &width, &height));
            if (width != size || height != size) return false;
            fixed (uint* output = pixels)
                Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<nint, nint, uint, uint, uint*, int>)table[7])
                    (source, 0, (uint)size * 4, (uint)(size * size) * 4, output));
            int left = size, top = size, right = -1, bottom = -1;
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++)
                {
                    if ((pixels[y * size + x] >> 24) == 0) continue;
                    left = Math.Min(left, x);
                    right = Math.Max(right, x);
                    top = Math.Min(top, y);
                    bottom = Math.Max(bottom, y);
                }
            return Math.Max(right - left + 1, bottom - top + 1) >= size * 3 / 4;
        }
        finally { ComVtbl.Release(source); }
    }
}
