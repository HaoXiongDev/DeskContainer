using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed unsafe partial class DesktopShellClipboard
{
    private static readonly uint Excluded = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint IncludeHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");

    [LibraryImport("user32.dll")] private static partial nint GetClipboardData(uint format);
    [LibraryImport("user32.dll", SetLastError = true)] public static partial int AddClipboardFormatListener(nint window);
    [LibraryImport("user32.dll")] public static partial int RemoveClipboardFormatListener(nint window);
    [LibraryImport("shell32.dll")] private static partial int SHCreateDataObject(nint parent, uint count,
        nint children, nint inner, in Guid iid, out nint data);

    // Delayed rendering may call back into the owner. Read on a worker and discard stale results.
    public static (string[] Paths, string? Text) ReadShelf(uint sequence)
    {
        for (int attempt = 0; attempt < 6; attempt++)
        {
            if (sequence != GetClipboardSequenceNumber()) break;
            if (OpenClipboard(0) == 0)
            {
                Thread.Sleep(10 << attempt);
                continue;
            }
            try
            {
                if (sequence != GetClipboardSequenceNumber() || IsClipboardFormatAvailable(Excluded) != 0 ||
                    (IsClipboardFormatAvailable(IncludeHistory) != 0 && !HistoryAllowed())) break;
                if (IsClipboardFormatAvailable(15) != 0)
                    return (FileDropTarget.ReadDropHandle(GetClipboardData(15)), null);
                if (IsClipboardFormatAvailable(13) == 0) break;
                nint memory = GetClipboardData(13);
                if (memory == 0) break;
                nuint bytes = GlobalSize(memory);
                if (bytes is < 2 or > 2097152) break;
                nint address = GlobalLock(memory);
                if (address == 0) break;
                try
                {
                    var chars = new ReadOnlySpan<char>((void*)address, (int)bytes / 2);
                    int end = chars.IndexOf('\0');
                    return ([], (end < 0 ? chars : chars[..end]).ToString());
                }
                finally { GlobalUnlock(memory); }
            }
            finally { CloseClipboard(); }
        }
        return ([], null);
    }

    private static bool HistoryAllowed()
    {
        nint memory = GetClipboardData(IncludeHistory);
        if (memory == 0 || GlobalSize(memory) < 4) return false;
        nint address = GlobalLock(memory);
        if (address == 0) return false;
        try { return *(uint*)address == 1; }
        finally { GlobalUnlock(memory); }
    }

    public void CopyFile(nint owner, string path)
    {
        nint data = DesktopShellSession.FileData(path, owner);
        try { Set(data, false); }
        finally { ComVtbl.Release(data); }
    }

    public static void DragShelfItem(nint owner, string value, bool file, Func<bool> cancelled)
    {
        nint data = file ? DesktopShellSession.FileData(value, owner) : CreateTextData(value);
        try { DesktopDropSource.Drag(data, cancelled, allowed: 1); }
        finally { ComVtbl.Release(data); }
    }

    private static nint CreateTextData(string text)
    {
        Guid iid = new("0000010E-0000-0000-C000-000000000046");
        Check(SHCreateDataObject(0, 0, 0, 0, in iid, out nint data), "SHCreateDataObject");
        try
        {
            nint memory = AllocateText(text);
            try
            {
                var format = new Format { Id = 13, Aspect = 1, Index = -1, Media = 1 };
                var medium = new Medium { Type = 1, Handle = memory };
                var set = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int, int>)(*(nint**)data)[7];
                Check(set(data, &format, &medium, 1), "IDataObject::SetData");
                memory = 0;
                return data;
            }
            finally { if (memory != 0) GlobalFree(memory); }
        }
        catch
        {
            ComVtbl.Release(data);
            throw;
        }
    }
}
