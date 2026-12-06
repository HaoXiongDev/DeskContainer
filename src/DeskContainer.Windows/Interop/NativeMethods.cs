using System.Runtime.InteropServices;

namespace DeskContainer.Windows.Interop;

/// <summary>
/// Win32 and Shell entry points used by the stage 1 desktop shell session.
/// </summary>
internal static partial class NativeMethods
{
    // HRESULT values. S_FALSE is success with "no" semantics and must not be treated as a failure.
    public const int S_OK = 0;
    public const int S_FALSE = 1;
    public const int RPC_E_CHANGED_MODE = unchecked((int)0x80010106);
    public const int E_NOINTERFACE = unchecked((int)0x80004002);
    public const int E_POINTER = unchecked((int)0x80004003);
    public const int E_FAIL = unchecked((int)0x80004005);

    // CoInitializeEx flags.
    public const uint COINIT_APARTMENTTHREADED = 0x2;

    // CoCreateInstance flags. CLSID_ShellWindows is registered as LocalServer32
    // (rundll32.exe shell32.dll,SHCreateLocalServerRunDll), not as an in-proc server, so
    // CLSCTX_ALL is used and COM selects the registered activation path.
    public const uint CLSCTX_ALL = 0x17;

    // ShellWindowTypeConstants / ShellWindowFindWindowOptions (ExDisp.h).
    public const int SWC_DESKTOP = 0x8;
    public const int SWFO_NEEDDISPATCH = 0x1;

    // _SVGIO (ShObjIdl_core.h).
    public const uint SVGIO_SELECTION = 0x00000001;
    public const uint SVGIO_ALLVIEW = 0x00000002;

    // _SVSIF (ShObjIdl_core.h).
    public const uint SVSI_POSITIONITEM = 0x00000080;
    public const uint SVSI_NOTAKEFOCUS = 0x40000000;
    public const uint SVSI_NOSTATECHANGE = 0x80000000;

    // _SIGDN (ShObjIdl_core.h).
    public const int SIGDN_DESKTOPABSOLUTEPARSING = unchecked((int)0x80028000);

    public static readonly Guid CLSID_ShellWindows = new("9BA05972-F6A8-11CF-A442-00A0C90A8F39");
    public static readonly Guid IID_IShellWindows = new("85CB6900-4D95-11CF-960C-0080C7F4EE85");
    public static readonly Guid IID_IServiceProvider = new("6D5140C1-7436-11CE-8034-00AA006009FA");
    public static readonly Guid SID_STopLevelBrowser = new("4C96BE40-915C-11CF-99D3-00AA004AE837");
    public static readonly Guid IID_IShellBrowser = new("000214E2-0000-0000-C000-000000000046");
    public static readonly Guid IID_IShellView = new("000214E3-0000-0000-C000-000000000046");
    public static readonly Guid IID_IFolderView = new("CDE725B0-CCC9-4519-917E-325D72FAB4CE");
    public static readonly Guid IID_IEnumIDList = new("000214F2-0000-0000-C000-000000000046");
    public static readonly Guid IID_IShellFolder = new("000214E6-0000-0000-C000-000000000046");
    public static readonly Guid CLSID_FileOperation = new("3AD05575-8857-4850-9277-11B85BDB8E09");
    public static readonly Guid IID_IFileOperation = new("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8");
    public static readonly Guid IID_IShellItem = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    [LibraryImport("ole32.dll")]
    public static partial int CoInitializeEx(IntPtr pvReserved, uint dwCoInit);

    [LibraryImport("ole32.dll")]
    public static partial void CoUninitialize();

    [LibraryImport("ole32.dll")]
    public static partial int CoCreateInstance(
        in Guid rclsid,
        IntPtr pUnkOuter,
        uint dwClsContext,
        in Guid riid,
        out IntPtr ppv);

    [LibraryImport("ole32.dll")]
    public static partial void CoTaskMemFree(IntPtr pv);

    [LibraryImport("shell32.dll")]
    public static partial int SHGetIDListFromObject(IntPtr punk, out IntPtr ppidl);

    [LibraryImport("shell32.dll")]
    public static partial int SHGetNameFromIDList(IntPtr pidl, int sigdnName, out IntPtr ppszName);

    [LibraryImport("shell32.dll")]
    public static partial IntPtr ILCombine(IntPtr pidl1, IntPtr pidl2);

    [LibraryImport("shell32.dll")]
    public static partial IntPtr ILClone(IntPtr pidl);

    [LibraryImport("shell32.dll")]
    public static partial void ILFree(IntPtr pidl);

    [LibraryImport("shell32.dll")]
    public static partial uint ILGetSize(IntPtr pidl);

    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    public static partial int SHCreateItemFromParsingName(string pszPath, IntPtr pbc, in Guid riid, out IntPtr ppv);

    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(nint window, out uint processId);
}

/// <summary>
/// Win32 POINT (two 32-bit signed components), used for Shell view coordinates.
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Point
{
    public int X;
    public int Y;

    public Point(int x, int y)
    {
        X = x;
        Y = y;
    }

    public override readonly string ToString() => $"({X}, {Y})";
}
