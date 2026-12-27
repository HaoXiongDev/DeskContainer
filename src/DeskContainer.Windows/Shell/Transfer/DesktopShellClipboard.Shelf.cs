using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed partial class DesktopShellClipboard
{
    public void CopyFile(nint owner, string path)
    {
        nint data = DesktopShellSession.FileData(path, owner);
        try { Set(data, false); }
        finally { ComVtbl.Release(data); }
    }

    public static void DragShelfFile(nint owner, string path, Func<bool> cancelled)
    {
        nint data = DesktopShellSession.FileData(path, owner);
        try { DesktopDropSource.Drag(data, cancelled, allowed: 1); }
        finally { ComVtbl.Release(data); }
    }
}
