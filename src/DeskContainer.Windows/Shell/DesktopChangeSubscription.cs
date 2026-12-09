using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public sealed partial class DesktopChangeSubscription : IDisposable
{
    private readonly List<uint> _registrations = [];
    [StructLayout(LayoutKind.Sequential)]
    private struct Entry { public nint Pidl; public int Recursive; }
    [LibraryImport("shell32.dll")]
    private static partial int SHGetSpecialFolderLocation(nint owner, int folder, out nint pidl);
    [LibraryImport("shell32.dll")]
    private static partial uint SHChangeNotifyRegister(nint window, int sources, int events, uint message, int count, in Entry entry);
    [LibraryImport("shell32.dll")]
    private static partial int SHChangeNotifyDeregister(uint registration);
    [LibraryImport("shell32.dll")]
    private static partial nint SHChangeNotification_Lock(nint change, uint process, out nint pidls, out int events);
    [LibraryImport("shell32.dll")]
    private static partial int SHChangeNotification_Unlock(nint change);

    public DesktopChangeSubscription(nint window, uint message)
    {
        try
        {
            // The virtual desktop and its user/public file-system directories have separate
            // event sources. Each registration uses exactly one entry, as required by Shell.
            foreach (int folder in new[] { 0, 0x10, 0x19 })
            {
                int hr = SHGetSpecialFolderLocation(0, folder, out nint root);
                if (hr < 0) throw new DesktopShellException("SHGetSpecialFolderLocation", hr);
                try
                {
                    var entry = new Entry { Pidl = root, Recursive = 1 };
                    uint registration = SHChangeNotifyRegister(window, folder == 0 ? 0x8002 : 0x9003, 0x20001, message, 1, in entry);
                    if (registration == 0) throw new InvalidOperationException("无法注册桌面重命名通知。");
                    _registrations.Add(registration);
                }
                finally { Interop.NativeMethods.CoTaskMemFree(root); }
            }
        }
        catch { Dispose(); throw; }
    }

    public static (string OldName, string NewName)? ReadRename(nuint change, nint process)
    {
        nint locked = SHChangeNotification_Lock((nint)change, (uint)process, out nint pidls, out int events);
        if (locked == 0) return null;
        try
        {
            if ((events & 0x20001) == 0 || pidls == 0) return null;
            string? oldName = ShellPidl.GetDesktopAbsoluteParsingName(Marshal.ReadIntPtr(pidls), out _);
            string? newName = ShellPidl.GetDesktopAbsoluteParsingName(Marshal.ReadIntPtr(pidls, IntPtr.Size), out _);
            return oldName is not null && newName is not null ? (oldName, newName) : null;
        }
        finally { SHChangeNotification_Unlock(locked); }
    }

    public void Dispose()
    {
        foreach (uint registration in _registrations) SHChangeNotifyDeregister(registration);
        _registrations.Clear();
    }
}
