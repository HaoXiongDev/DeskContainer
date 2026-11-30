using System.Runtime.InteropServices;

namespace DeskContainer.Windows.Interop;

/// <summary>
/// IShellWindows (ExDisp.h) is a dual IDispatch interface. It is consumed through its native
/// vtable so that the 32-bit <c>long *phwnd</c> out parameter and the x64 VARIANT layout are
/// exactly those of the Windows SDK declaration, with no managed marshalling in between.
/// Vtable order: IUnknown 0-2, IDispatch 3-6, IShellWindows get_Count 7 ... FindWindowSW 15.
/// </summary>
internal unsafe readonly struct ShellWindows
{
    private readonly IntPtr _instance;

    public ShellWindows(IntPtr instance) => _instance = instance;

    public IntPtr Instance => _instance;

    public int FindWindowSW(
        Variant* location,
        Variant* locationRoot,
        int windowClass,
        out int windowHandle,
        int options,
        out IntPtr dispatch)
    {
        ShellWindowsVtbl* vtable = *(ShellWindowsVtbl**)_instance;
        int hwnd = 0;
        IntPtr dispatchLocal = IntPtr.Zero;
        int hr = vtable->FindWindowSW(
            _instance,
            location,
            locationRoot,
            windowClass,
            &hwnd,
            options,
            &dispatchLocal);

        windowHandle = hwnd;
        dispatch = dispatchLocal;
        return hr;
    }
}

/// <summary>
/// Native IShellWindows vtable. Slot order and parameter shapes are copied from
/// <c>D:\Windows Kits\10\Include\10.0.26100.0\um\ExDisp.h</c> (interface at line 2528,
/// FindWindowSW at line 2565, vtable at line 2585). Only FindWindowSW is called; the other
/// slots exist so the struct layout matches the SDK exactly.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct ShellWindowsVtbl
{
    // IUnknown.
    public delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int> QueryInterface;
    public delegate* unmanaged[Stdcall]<IntPtr, uint> AddRef;
    public delegate* unmanaged[Stdcall]<IntPtr, uint> Release;

    // IDispatch.
    public delegate* unmanaged[Stdcall]<IntPtr, uint*, int> GetTypeInfoCount;
    public delegate* unmanaged[Stdcall]<IntPtr, uint, uint, IntPtr*, int> GetTypeInfo;
    public delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, uint, uint, int*, int> GetIDsOfNames;
    public delegate* unmanaged[Stdcall]<IntPtr, int, Guid*, uint, ushort, IntPtr, IntPtr, IntPtr, IntPtr*, int> Invoke;

    // IShellWindows.
    public delegate* unmanaged[Stdcall]<IntPtr, int*, int> get_Count;
    public delegate* unmanaged[Stdcall]<IntPtr, Variant, IntPtr*, int> Item;
    public delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int> _NewEnum;
    public delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int, int, int*, int> Register;
    public delegate* unmanaged[Stdcall]<IntPtr, int, Variant*, Variant*, int, int*, int> RegisterPending;
    public delegate* unmanaged[Stdcall]<IntPtr, int, int> Revoke;
    public delegate* unmanaged[Stdcall]<IntPtr, int, Variant*, int> OnNavigate;
    public delegate* unmanaged[Stdcall]<IntPtr, int, short, int> OnActivated;
    public delegate* unmanaged[Stdcall]<IntPtr, Variant*, Variant*, int, int*, int, IntPtr*, int> FindWindowSW;
    public delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr, int> OnCreated;
    public delegate* unmanaged[Stdcall]<IntPtr, short, int> ProcessAttachDetach;
}
