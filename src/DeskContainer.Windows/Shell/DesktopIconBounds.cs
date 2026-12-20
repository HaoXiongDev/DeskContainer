using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

internal static unsafe partial class DesktopIconBounds
{
    private const uint ObjIdClient = 0xFFFFFFFCu;
    private const int MaxReadCount = 512;
    private static readonly Guid AccessibleId = new("618736e0-3c3d-11cf-810c-00aa00389b71");

    [LibraryImport("oleacc.dll")]
    private static partial int AccessibleObjectFromWindow(nint hwnd, uint objectId, in Guid interfaceId, out nint accessible);

    public static IReadOnlyList<Win32.Rect> Read(nint iconWindow)
    {
        if (iconWindow == 0) return [];
        nint windowContext = Win32.GetWindowDpiAwarenessContext(iconWindow);
        nint previousContext = windowContext != 0 ? Win32.SetThreadDpiAwarenessContext(windowContext) : 0;
        nint accessible = 0;
        try
        {
            if (AccessibleObjectFromWindow(iconWindow, ObjIdClient, in AccessibleId, out accessible) < 0 || accessible == 0)
                return [];
            nint* vtable = *(nint**)accessible;
            // IAccessible vtable slots (oleacc.h): 8 = get_accChildCount, 22 = accLocation.
            var getChildCount = (delegate* unmanaged[Stdcall]<nint, int*, int>)vtable[8];
            int count = 0;
            if (getChildCount(accessible, &count) < 0 || count <= 0) return [];
            var accLocation = (delegate* unmanaged[Stdcall]<nint, int*, int*, int*, int*, Variant, int>)vtable[22];
            int limit = Math.Min(count, MaxReadCount);
            var bounds = new List<Win32.Rect>(limit);
            for (int index = 1; index <= limit; index++)
            {
                int left = 0, top = 0, width = 0, height = 0;
                if (accLocation(accessible, &left, &top, &width, &height, Variant.FromInt32(index)) == 0 &&
                    width > 0 && height > 0)
                {
                    bounds.Add(new(left, top, width, height));
                }
            }
            return bounds;
        }
        finally
        {
            if (accessible != 0) ComVtbl.Release(accessible);
            if (previousContext != 0) Win32.SetThreadDpiAwarenessContext(previousContext);
        }
    }
}
