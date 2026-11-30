using System.Runtime.InteropServices.Marshalling;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

internal static class ComRelease
{
    /// <summary>
    /// Deterministically releases a source-generated COM wrapper. ComObject.FinalRelease is the
    /// public release entry point for the ComWrappers-based RCW created by the converter; its
    /// internal guard makes a second call harmless.
    /// </summary>
    public static void FinalRelease(object? comObject)
    {
        if (comObject is ComObject instance)
        {
            instance.FinalRelease();
        }
    }
}

/// <summary>
/// Creates unique wrappers with their own COM references. Callers still release the raw
/// pointers they received from native calls, and FinalRelease disposes each wrapper.
/// </summary>
internal static class ComInterfaceConverter
{
    public static unsafe IComServiceProvider ToServiceProvider(IntPtr pointer) =>
        UniqueComInterfaceMarshaller<IComServiceProvider>.ConvertToManaged((void*)pointer)!;

    public static unsafe IShellBrowser ToShellBrowser(IntPtr pointer) =>
        UniqueComInterfaceMarshaller<IShellBrowser>.ConvertToManaged((void*)pointer)!;

    public static unsafe IFolderView ToFolderView(IntPtr pointer) =>
        UniqueComInterfaceMarshaller<IFolderView>.ConvertToManaged((void*)pointer)!;

    public static unsafe IEnumIDList ToEnumIdList(IntPtr pointer) =>
        UniqueComInterfaceMarshaller<IEnumIDList>.ConvertToManaged((void*)pointer)!;

    public static unsafe IFileOperation ToFileOperation(IntPtr pointer) =>
        UniqueComInterfaceMarshaller<IFileOperation>.ConvertToManaged((void*)pointer)!;
}
