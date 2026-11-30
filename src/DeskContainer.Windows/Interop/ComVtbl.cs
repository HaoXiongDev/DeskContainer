namespace DeskContainer.Windows.Interop;

/// <summary>
/// Minimal IUnknown vtable access for raw COM pointers. Used only where an interface is
/// deliberately handled as a native vtable (IShellWindows) or where a specific IID must be
/// queried without a generated interface for the source object (IShellView -> IFolderView).
/// </summary>
internal static unsafe class ComVtbl
{
    public static int QueryInterface(IntPtr instance, Guid iid, out IntPtr result)
    {
        result = IntPtr.Zero;
        if (instance == IntPtr.Zero)
        {
            return NativeMethods.E_POINTER;
        }

        IntPtr* vtable = *(IntPtr**)instance;
        var queryInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtable[0];
        IntPtr local = IntPtr.Zero;
        int hr = queryInterface(instance, &iid, &local);
        if (hr >= 0)
        {
            result = local;
        }
        else if (local != IntPtr.Zero)
        {
            // A failing QueryInterface must not hand back a reference, but release defensively.
            Release(local);
        }

        return hr;
    }

    public static uint Release(IntPtr instance)
    {
        if (instance == IntPtr.Zero)
        {
            return 0;
        }

        IntPtr* vtable = *(IntPtr**)instance;
        var release = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtable[2];
        return release(instance);
    }
}
