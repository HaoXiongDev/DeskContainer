using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public sealed partial class DesktopChangeSubscription : IDisposable
{
    private readonly List<uint> _registrations = [];
    private readonly List<nint> _roots = [];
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
    [LibraryImport("shell32.dll")]
    private static partial int ILIsParent(nint parent, nint child, int immediate);
    [LibraryImport("shell32.dll")]
    private static partial int ILIsEqual(nint first, nint second);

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
                _roots.Add(root);
                var entry = new Entry { Pidl = root };
                const int changes = 0x20001 | 0x001E | 0x3800; // Rename, create, delete and update.
                uint registration = SHChangeNotifyRegister(window, folder == 0 ? 0x8002 : 0x8003, changes, message, 1, in entry);
                if (registration == 0) throw new InvalidOperationException("无法注册桌面变更通知。");
                _registrations.Add(registration);
            }
        }
        catch { Dispose(); throw; }
    }

    public bool TryReadDesktopChange(nuint change, nint process, out (string OldName, string NewName)? rename)
        => TryReadDesktopChange(change, process, out rename, out _);

    public bool TryReadDesktopChange(nuint change, nint process, out (string OldName, string NewName)? rename,
        out string? affectedItem)
    {
        rename = null;
        affectedItem = null;
        nint locked = SHChangeNotification_Lock((nint)change, (uint)process, out nint pidls, out int events);
        if (locked == 0) return false;
        try
        {
            if (pidls == 0) return false;
            nint first = Marshal.ReadIntPtr(pidls);
            bool isRename = (events & 0x20001) != 0;
            nint second = isRename ? Marshal.ReadIntPtr(pidls, IntPtr.Size) : 0;
            if (!IsDesktopItem(first) && !IsDesktopItem(second)) return false;
            if (isRename) rename = ParseRename(first, second);
            else if ((events & 0x1000) == 0 && first != 0)
                affectedItem = ShellPidl.GetDesktopAbsoluteParsingName(first, out _);
            return true;
        }
        finally { SHChangeNotification_Unlock(locked); }
    }

    private bool IsDesktopItem(nint item) => item != 0 &&
        _roots.Any(root => ILIsEqual(root, item) != 0 || ILIsParent(root, item, 1) != 0);

    private static (string OldName, string NewName)? ParseRename(nint first, nint second)
    {
        if (first == 0 || second == 0) return null;
        string? oldName = ShellPidl.GetDesktopAbsoluteParsingName(first, out _);
        string? newName = ShellPidl.GetDesktopAbsoluteParsingName(second, out _);
        return oldName is not null && newName is not null ? (oldName, newName) : null;
    }

    public static (string OldName, string NewName)? ReadRename(nuint change, nint process)
    {
        nint locked = SHChangeNotification_Lock((nint)change, (uint)process, out nint pidls, out int events);
        if (locked == 0) return null;
        try
        {
            if ((events & 0x20001) == 0 || pidls == 0) return null;
            return ParseRename(Marshal.ReadIntPtr(pidls), Marshal.ReadIntPtr(pidls, IntPtr.Size));
        }
        finally { SHChangeNotification_Unlock(locked); }
    }

    public void Dispose()
    {
        foreach (uint registration in _registrations) SHChangeNotifyDeregister(registration);
        _registrations.Clear();
        foreach (nint root in _roots) Interop.NativeMethods.CoTaskMemFree(root);
        _roots.Clear();
    }
}
