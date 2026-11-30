using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

internal static class ShellPidl
{
    /// <summary>
    /// Concatenates a parent absolute PIDL with a child PIDL. The desktop namespace root can
    /// legitimately produce a null or empty parent ID list; in that case the child is already
    /// root-relative (absolute) and is cloned.
    /// </summary>
    public static IntPtr Combine(IntPtr parent, IntPtr child)
    {
        if (child == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        return parent == IntPtr.Zero
            ? NativeMethods.ILClone(child)
            : NativeMethods.ILCombine(parent, child);
    }

    public static string? GetDesktopAbsoluteParsingName(IntPtr absolutePidl, out int hresult)
    {
        hresult = NativeMethods.SHGetNameFromIDList(
            absolutePidl,
            NativeMethods.SIGDN_DESKTOPABSOLUTEPARSING,
            out IntPtr namePointer);

        if (hresult < 0 || namePointer == IntPtr.Zero)
        {
            if (namePointer != IntPtr.Zero)
            {
                NativeMethods.CoTaskMemFree(namePointer);
            }

            if (hresult >= 0)
            {
                hresult = NativeMethods.E_FAIL;
            }

            return null;
        }

        try
        {
            return System.Runtime.InteropServices.Marshal.PtrToStringUni(namePointer);
        }
        finally
        {
            NativeMethods.CoTaskMemFree(namePointer);
        }
    }

    public static void Free(IntPtr pidl)
    {
        if (pidl != IntPtr.Zero)
        {
            NativeMethods.ILFree(pidl);
        }
    }
}
