using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed unsafe partial class DesktopShellClipboard : IDisposable
{
    private static readonly ushort PreferredEffect = (ushort)RegisterClipboardFormat("Preferred DropEffect");
    private static readonly uint ShellIdList = RegisterClipboardFormat("Shell IDList Array");
    private static readonly ushort Descriptor = (ushort)RegisterClipboardFormat("FileGroupDescriptorW");

    private nint _owned;
    private uint _ownedEffect;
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
            _ownedEffect = cut ? Move : Copy;
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    private static nint AllocateText(string text)
    {
        const uint movableZeroInitialized = 0x42;
        nint memory = GlobalAlloc(movableZeroInitialized, checked((nuint)(text.Length + 1) * sizeof(char)));
        if (memory == 0) throw new OutOfMemoryException();
        try
        {
            nint address = GlobalLock(memory);
            if (address == 0) throw new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            try { text.AsSpan().CopyTo(new Span<char>((void*)address, text.Length)); }
            finally { GlobalUnlock(memory); }

            return memory;
        }
        catch
        {
            GlobalFree(memory);
            throw;
        }
    }

    public static void SetText(nint owner, string text)
    {
        const uint unicodeText = 13;
        nint memory = AllocateText(text);
        try
        {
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

    public static (bool Paste, bool Shortcut) DesktopPasteOptions()
    {
        if (OpenData(out nint data) < 0 || data == 0) return default;
        try
        {
            var target = DesktopDropTarget.ResolveShellTarget(0, null);
            try
            {
                return (Accepts(ReadPreferredEffect(data)), Accepts(Link));

                bool Accepts(uint effect)
                {
                    uint allowed = effect;
                    int hr = target.DragEnter(data, PasteKeys(effect), default, ref allowed);
                    if (hr < 0) return false;
                    target.DragLeave();
                    return (allowed & effect) != 0;
                }
            }
            finally { ComRelease.FinalRelease(target); }
        }
        catch (DesktopShellException) { return default; }
        finally { ComVtbl.Release(data); }
    }

    private static int OpenData(out nint data)
    {
        // Clipboard listeners can hold it briefly after a copy.
        const int cannotOpen = unchecked((int)0x800401D0);
        int hr = OleGetClipboard(out data);
        for (int attempt = 0; hr == cannotOpen && attempt < 4; attempt++)
        {
            Thread.Sleep(5 << attempt);
            hr = OleGetClipboard(out data);
        }
        return hr;
    }

    public bool PasteFiles(string folder, nint owner, bool asShortcut = false)
    {
        uint sequence = GetClipboardSequenceNumber();
        return Paste(folder, owner, RequestedEffect(asShortcut), sequence, null);
    }

    private uint RequestedEffect(bool asShortcut) => asShortcut ? Link : IsCurrent ? _ownedEffect : 0;

    public Task<bool> PasteFilesAsync(string folder, bool asShortcut = false)
    {
        uint sequence = GetClipboardSequenceNumber();
        uint effect = RequestedEffect(asShortcut);
        return ShellTransfer.Run(() => Paste(folder, 0, effect, sequence, null));
    }

    public Task<string[]> PasteWithPathsAsync(string folder)
    {
        uint sequence = GetClipboardSequenceNumber();
        uint effect = RequestedEffect(false);
        return ShellTransfer.Run(() =>
        {
            var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Paste(folder, 0, effect, sequence, placed);
            return placed.ToArray();
        });
    }

    private const uint Copy = 1, Move = 2, Link = 4;

    // A Shell drop target expects the initiating mouse button and the requested modifier.
    private static uint PasteKeys(uint effect) => effect switch
    {
        Move => 0x05, // Shift + left button
        Link => 0x0D, // Ctrl + Shift + left button
        _ => 0x09, // Ctrl + left button
    };

    private static bool Paste(string folder, nint owner, uint effect, uint sequence, HashSet<string>? placed)
    {
        // Resolve the clipboard on the receiving STA. Never pass a raw COM pointer between apartments.
        if (sequence != GetClipboardSequenceNumber()) return false;
        Check(OpenData(out nint data), "OleGetClipboard");
        if (data == 0) return false;
        try
        {
            if (sequence != GetClipboardSequenceNumber()) return false;
            if (effect == 0) effect = ReadPreferredEffect(data);
            if (placed is not null || effect == Move)
            {
                // IFileOperation confirms moves and reports final names for group membership.
                string[] paths = FileDropTarget.ReadPaths(data).Where(Path.IsPathFullyQualified)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                if (paths.Length != 0 && effect != Link)
                {
                    if (placed is null) return DesktopShellSession.TransferFiles(paths, folder, true, owner);
                    using var results = new FileOperationResults();
                    bool completed = DesktopShellSession.TransferFiles(paths, folder, effect == Move, owner, results);
                    placed.UnionWith(results.Paths.Where(path =>
                        StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(path), folder)));
                    return completed;
                }
                if (placed is not null) CollectNewNames(data, folder, placed);
            }

            var (result, performed) = ShellTransfer.DropIntoFolder(data, owner, folder, PasteKeys(effect), default, effect);
            if (result != unchecked((int)0x800704C7)) Check(result, "IDropTarget::Drop");
            bool accepted = result >= 0 && (performed & effect) != 0;
            if (placed is not null) placed.RemoveWhere(path => !accepted || !Path.Exists(path));
            return accepted;
        }
        finally { ComVtbl.Release(data); }
    }

    // IDropTarget has no per-item callbacks. Only group new, unambiguous top-level names.
    private static void CollectNewNames(nint data, string folder, HashSet<string> candidates)
    {
        var format = new Format { Id = Descriptor, Aspect = 1, Index = -1, Media = 1 };
        Medium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, Format*, Medium*, int>)(*(nint**)data)[3];
        if (getData(data, &format, &medium) < 0) return;
        try
        {
            if (medium.Type != 1) return;
            nuint size = GlobalSize(medium.Handle);
            if (size < sizeof(uint) || size > int.MaxValue) return;
            nint memory = GlobalLock(medium.Handle);
            if (memory == 0) return;
            try
            {
                // FILEGROUPDESCRIPTORW contains a count followed by fixed-size FILEDESCRIPTORW entries.
                const int stride = 592, nameOffset = 72;
                uint count = *(uint*)memory;
                if (count > (size - sizeof(uint)) / stride) return;
                char[] invalid = Path.GetInvalidFileNameChars();
                for (int i = 0; i < count; i++)
                {
                    var name = new ReadOnlySpan<char>((void*)(memory + sizeof(uint) + i * stride + nameOffset), 260);
                    int end = name.IndexOf('\0');
                    if (end <= 0) continue;
                    name = name[..end];
                    if (name.IndexOfAny(invalid) >= 0 || name[^1] is '.' or ' ') continue;
                    string path = Path.Combine(folder, name.ToString());
                    if (!Path.Exists(path)) candidates.Add(path);
                }
            }
            finally { GlobalUnlock(medium.Handle); }
        }
        finally { ReleaseStgMedium(ref medium); }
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
            try { return (*(uint*)memory & 7) switch { Move => Move, Link => Link, _ => Copy }; }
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
