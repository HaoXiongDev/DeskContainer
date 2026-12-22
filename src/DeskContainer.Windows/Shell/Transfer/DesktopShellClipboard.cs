using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed unsafe partial class DesktopShellClipboard : IDisposable
{
    private static readonly ushort PreferredEffect = (ushort)RegisterClipboardFormat("Preferred DropEffect");
    private static readonly uint ShellIdList = RegisterClipboardFormat("Shell IDList Array");
    private nint _owned;
    public bool IsCurrent => _owned != 0 && OleIsCurrentClipboard(_owned) == 0;
    public static bool HasFilePaths => IsClipboardFormatAvailable(15) != 0 || IsClipboardFormatAvailable(ShellIdList) != 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct Format
    {
        public ushort Id;
        public nint TargetDevice;
        public uint Aspect;
        public int Index;
        public uint Media;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Medium
    {
        public uint Type;
        public nint Handle, Release;
    }

    internal void Set(nint data, bool cut)
    {
        const uint movable = 2;
        nint memory = GlobalAlloc(movable, sizeof(uint));
        if (memory == 0) throw new OutOfMemoryException();
        try
        {
            nint value = GlobalLock(memory);
            if (value == 0) throw new InvalidOperationException("无法写入 Shell 剪贴板格式。");
            *(uint*)value = cut ? 2u : 1u;
            GlobalUnlock(memory);

            var format = NewFormat();
            var medium = new Medium { Type = 1, Handle = memory };
            var setData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int, int>)(*(nint**)data)[7];
            Check(setData(data, &format, &medium, 1), "IDataObject::SetData");
            memory = 0; // IDataObject owns HGLOBAL after a successful SetData.
            Check(OleSetClipboard(data), "OleSetClipboard");
            ComVtbl.QueryInterface(data, new Guid("0000010E-0000-0000-C000-000000000046"), out nint owned);
            ComVtbl.Release(_owned);
            _owned = owned;
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    public static void SetText(nint owner, string text)
    {
        const uint movableZeroInitialized = 0x42, unicodeText = 13;
        nint memory = GlobalAlloc(movableZeroInitialized, checked((nuint)(text.Length + 1) * sizeof(char)));
        if (memory == 0) throw new OutOfMemoryException();
        try
        {
            nint address = GlobalLock(memory);
            if (address == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            try { text.AsSpan().CopyTo(new Span<char>((void*)address, text.Length)); }
            finally { GlobalUnlock(memory); }

            if (OpenClipboard(owner) == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            try
            {
                if (EmptyClipboard() == 0 || SetClipboardData(unicodeText, memory) == 0)
                    throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
                memory = 0; // Windows owns the Unicode buffer after a successful SetClipboardData.
            }
            finally { CloseClipboard(); }
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    public bool PasteFiles(string folder, nint owner, bool asShortcut = false) =>
        ReadTransfer()?.Execute(folder, owner, asShortcut) == true;

    public Task<bool> PasteFilesAsync(string folder, bool asShortcut = false)
    {
        // Never pass an STA clipboard interface or a desktop-layer HWND to the worker.
        var transfer = ReadTransfer();
        if (transfer is null) return Task.FromResult(false);
        return ShellTransfer.Run(() => transfer.Execute(folder, 0, asShortcut));
    }

    public Task<string[]> PasteWithPathsAsync(string folder)
    {
        var transfer = ReadTransfer();
        if (transfer is null) return Task.FromResult(Array.Empty<string>());
        return ShellTransfer.Run(() =>
        {
            using var results = new FileOperationResults();
            DesktopShellSession.TransferFiles(transfer.Paths, folder, transfer.Move, 0, results);
            return results.Paths.Where(path => StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(path), folder))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        });
    }

    private Transfer? ReadTransfer()
    {
        // Use our original STA data object for an in-process paste. Shell may read it synchronously.
        if (IsCurrent) return ReadTransfer(_owned);
        Check(OleGetClipboard(out nint data), "OleGetClipboard");
        if (data == 0) return null;
        try { return ReadTransfer(data); }
        finally { ComVtbl.Release(data); }
    }

    private static Transfer? ReadTransfer(nint data)
    {
        string[] paths = FileDropTarget.ReadPaths(data).Where(Path.IsPathFullyQualified)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return paths.Length == 0 ? null : new Transfer(paths, ReadPreferredEffect(data) == 2);
    }

    private sealed record Transfer(string[] Paths, bool Move)
    {
        public bool Execute(string folder, nint owner, bool asShortcut)
        {
            if (!asShortcut) return DesktopShellSession.TransferFiles(Paths, folder, Move, owner);
            foreach (string path in Paths) DesktopShellSession.CreateShortcut(folder, path);
            return true;
        }
    }

    [LibraryImport("user32.dll")]
    public static partial uint GetClipboardSequenceNumber();

    private static uint ReadPreferredEffect(nint data)
    {
        var format = NewFormat();
        Medium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
        if (getData(data, &format, &medium) < 0) return 1;
        try
        {
            if (medium.Type != 1 || GlobalSize(medium.Handle) < sizeof(uint)) return 1;
            nint memory = GlobalLock(medium.Handle);
            if (memory == 0) return 1;
            try { return (*(uint*)memory & 2) != 0 ? 2u : 1u; }
            finally { GlobalUnlock(medium.Handle); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    private static Format NewFormat() => new() { Id = PreferredEffect, Aspect = 1, Index = -1, Media = 1 };

    private static void Check(int hr, string operation)
    {
        if (hr < 0) throw new DesktopShellException(operation, hr);
    }

    public void Dispose()
    {
        if (_owned == 0) return;
        if (OleIsCurrentClipboard(_owned) == 0) OleFlushClipboard();
        ComVtbl.Release(_owned);
        _owned = 0;
    }

    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint memory);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial nint GlobalLock(nint memory);
    [LibraryImport("kernel32.dll")] private static partial int GlobalUnlock(nint memory);
    [LibraryImport("kernel32.dll")] private static partial nuint GlobalSize(nint memory);
    [LibraryImport("ole32.dll")] private static partial int OleGetClipboard(out nint data);
    [LibraryImport("ole32.dll")] private static partial void ReleaseStgMedium(ref Medium medium);
    [LibraryImport("ole32.dll")] private static partial int OleSetClipboard(nint data);
    [LibraryImport("ole32.dll")] private static partial int OleIsCurrentClipboard(nint data);
    [LibraryImport("ole32.dll")] private static partial int OleFlushClipboard();
    [LibraryImport("user32.dll", SetLastError = true)] private static partial int OpenClipboard(nint owner);
    [LibraryImport("user32.dll", SetLastError = true)] private static partial int EmptyClipboard();
    [LibraryImport("user32.dll", SetLastError = true)] private static partial nint SetClipboardData(uint format, nint memory);
    [LibraryImport("user32.dll")] private static partial int CloseClipboard();
    [LibraryImport("user32.dll")] private static partial int IsClipboardFormatAvailable(uint format);
    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string format);
}
