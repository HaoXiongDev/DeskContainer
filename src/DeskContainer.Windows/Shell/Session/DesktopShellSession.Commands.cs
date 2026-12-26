using System.Buffers;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed unsafe partial class DesktopShellSession
{
    private static readonly Guid DataObjectId = new("0000010E-0000-0000-C000-000000000046");

    public void CopySelection(IReadOnlyList<string> names, nint owner, DesktopShellClipboard clipboard, bool cut, IReadOnlyList<ReadOnlyMemory<byte>>? expectedIds = null)
    {
        nint data = GetSelectionObject(names, owner, DataObjectId, expectedIds: expectedIds);
        try { clipboard.Set(data, cut); }
        finally { ComVtbl.Release(data); }
    }
    public void RefreshView()
    {
        EnsureUsable();
        var refresh = (delegate* unmanaged[Stdcall]<nint, int>)(*(nint**)_shellView)[8];
        int hr = refresh(_shellView);
        if (hr < 0) throw new DesktopShellException("IShellView::Refresh", hr);
    }

    public DesktopShellMenu CreateMenu(IReadOnlyList<string> names, nint owner, IReadOnlyList<ReadOnlyMemory<byte>>? expectedIds = null)
    {
        EnsureUsable();
        nint pointer = 0;
        var iid = DesktopShellMenu.InterfaceId;
        if (names.Count == 0)
        {
            // Explorer's live view supplies the current Paste state and the system undo history.
            // IShellView::GetItemObject(SVGIO_BACKGROUND).
            var getItem = (delegate* unmanaged[Stdcall]<nint, uint, Guid*, nint*, int>)(*(nint**)_shellView)[15];
            int hr = getItem(_shellView, 0, &iid, &pointer);
            if (hr < 0 || pointer == 0)
                return TryCreateLocalBackgroundMenu(owner) ??
                    throw new DesktopShellException("IShellView::GetItemObject", hr < 0 ? hr : NativeMethods.E_NOINTERFACE);
            try { return new DesktopShellMenu(pointer, background: true, () => TryCreateLocalBackgroundMenu(owner)); }
            finally { ComVtbl.Release(pointer); }
        }
        pointer = GetSelectionObject(names, owner, iid, local: true, expectedIds);

        try { return new DesktopShellMenu(pointer, names.Count == 0); }
        finally { ComVtbl.Release(pointer); }
    }

    public static DesktopShellMenu? TryCreateLocalBackgroundMenu(nint owner)
    {
        if (SHGetDesktopFolder(out nint folder) < 0 || folder == 0) return null;
        nint localMenu = 0;
        try
        {
            Guid iid = DesktopShellMenu.InterfaceId;
            // Local extensions supply bitmap handles usable in this process.
            var createViewObject = (delegate* unmanaged[Stdcall]<nint, nint, Guid*, nint*, int>)(*(nint**)folder)[8];
            return createViewObject(folder, owner, &iid, &localMenu) >= 0 && localMenu != 0
                ? new DesktopShellMenu(localMenu, background: true) : null;
        }
        finally
        {
            ComVtbl.Release(localMenu);
            ComVtbl.Release(folder);
        }
    }

    public static DesktopShellMenu? TryCreateCachedSelectionMenu(IReadOnlyList<ReadOnlyMemory<byte>> childIdLists, nint owner)
    {
        if (childIdLists.Count == 0) return null;
        for (int i = 0; i < childIdLists.Count; i++)
            if (childIdLists[i].IsEmpty) return null;

        if (SHGetDesktopFolder(out nint folder) < 0 || folder == 0) return null;
        nint pointer = 0;
        var handles = new MemoryHandle[childIdLists.Count];
        int pinned = 0;
        try
        {
            var pidls = new nint[childIdLists.Count];
            for (; pinned < childIdLists.Count; pinned++)
            {
                handles[pinned] = childIdLists[pinned].Pin();
                pidls[pinned] = (nint)handles[pinned].Pointer;
            }
            Guid iid = DesktopShellMenu.InterfaceId;
            var getUiObject = (delegate* unmanaged[Stdcall]<nint, nint, uint, nint*, Guid*, nint, nint*, int>)(*(nint**)folder)[10];
            fixed (nint* children = pidls)
            {
                int hr = getUiObject(folder, owner, (uint)pidls.Length, children, &iid, 0, &pointer);
                if (hr < 0 || pointer == 0)
                {
                    ComVtbl.Release(pointer);
                    return null;
                }
            }
            try { return new DesktopShellMenu(pointer, background: false); }
            finally { ComVtbl.Release(pointer); }
        }
        finally
        {
            for (int i = 0; i < pinned; i++) handles[i].Dispose();
            ComVtbl.Release(folder);
        }
    }

    private nint GetSelectionObject(IReadOnlyList<string> names, nint owner, Guid iid, bool local = false, IReadOnlyList<ReadOnlyMemory<byte>>? expectedIds = null)
    {
        EnsureUsable();
        using var enumeration = Enumerate(NativeMethods.SVGIO_ALLVIEW);
        var items = enumeration.Items.ToDictionary(item => item.ParsingName, item => item.ChildPidl,
            StringComparer.OrdinalIgnoreCase);
        if (expectedIds is not null && expectedIds.Count != names.Count)
            throw new ArgumentException("选区与 Shell 标识数量不一致。", nameof(expectedIds));
        var children = new nint[names.Count];
        for (int i = 0; i < names.Count; i++)
        {
            if (!items.TryGetValue(names[i], out children[i]) ||
                (expectedIds is not null && !CopyDesktopIdList(children[i]).Span.SequenceEqual(expectedIds[i].Span)))
                throw new InvalidOperationException("选区中的项目已更改。请刷新桌面后重试。");
        }

        int hr = local ? SHGetDesktopFolder(out nint folder) : _folderView.GetFolder(in NativeMethods.IID_IShellFolder, out folder);
        if (hr < 0 || folder == 0)
            throw new DesktopShellException("IFolderView::GetFolder", hr < 0 ? hr : NativeMethods.E_NOINTERFACE);
        try
        {
            fixed (nint* pidls = children)
                return GetUiObject(folder, owner, (uint)children.Length, pidls, iid);
        }
        finally { ComVtbl.Release(folder); }
    }

    private static nint GetUiObject(nint folder, nint owner, uint count, nint* pidls, Guid iid)
    {
        nint result = 0;
        var getUiObject = (delegate* unmanaged[Stdcall]<nint, nint, uint, nint*, Guid*, nint, nint*, int>)(*(nint**)folder)[10];
        int hr = getUiObject(folder, owner, count, pidls, &iid, 0, &result);
        if (hr < 0 || result == 0)
        {
            ComVtbl.Release(result);
            throw new DesktopShellException("IShellFolder::GetUIObjectOf", hr < 0 ? hr : NativeMethods.E_NOINTERFACE);
        }
        return result;
    }

    public uint DragSelection(IReadOnlyList<string> names, nint owner, Func<bool> cancelled, Action<nint> setData, IReadOnlyList<ReadOnlyMemory<byte>>? expectedIds = null)
        => DragSelection(names, owner, cancelled, setData, expectedIds, rightButton: false);

    public uint DragSelection(IReadOnlyList<string> names, nint owner, Func<bool> cancelled, Action<nint> setData,
        IReadOnlyList<ReadOnlyMemory<byte>>? expectedIds, bool rightButton)
    {
        nint data = GetSelectionObject(names, owner, DataObjectId, expectedIds: expectedIds);
        try
        {
            setData(data);
            return DesktopDropSource.Drag(data, cancelled, rightButton);
        }
        finally
        {
            setData(0);
            ComVtbl.Release(data);
        }
    }

    public static void WarmUpDesktopFolder()
    {
        if (SHGetDesktopFolder(out nint folder) >= 0 && folder != 0) ComVtbl.Release(folder);
    }

    public static uint? TryDragCachedSelection(IReadOnlyList<ReadOnlyMemory<byte>> childIdLists, nint owner,
        Func<bool> cancelled, Action<nint> setData, bool rightButton = false)
    {
        if (childIdLists.Count == 0) return null;
        for (int i = 0; i < childIdLists.Count; i++)
            if (childIdLists[i].IsEmpty) return null;

        if (SHGetDesktopFolder(out nint folder) < 0 || folder == 0) return null;
        nint data = 0;
        var handles = new MemoryHandle[childIdLists.Count];
        int pinned = 0;
        try
        {
            var pidls = new nint[childIdLists.Count];
            for (; pinned < childIdLists.Count; pinned++)
            {
                handles[pinned] = childIdLists[pinned].Pin();
                pidls[pinned] = (nint)handles[pinned].Pointer;
            }
            var iid = DataObjectId;
            var getUiObject = (delegate* unmanaged[Stdcall]<nint, nint, uint, nint*, Guid*, nint, nint*, int>)(*(nint**)folder)[10];
            fixed (nint* children = pidls)
            {
                int hr = getUiObject(folder, owner, (uint)pidls.Length, children, &iid, 0, &data);
                if (hr < 0 || data == 0)
                {
                    ComVtbl.Release(data);
                    return null;
                }
            }
        }
        finally
        {
            for (int i = 0; i < pinned; i++) handles[i].Dispose();
            ComVtbl.Release(folder);
        }

        try
        {
            setData(data);
            return DesktopDropSource.Drag(data, cancelled, rightButton);
        }
        finally
        {
            setData(0);
            ComVtbl.Release(data);
        }
    }

    public static nint GetDesktopFolderDropTarget(nint owner)
        => GetItemDropTarget(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), owner);

    internal static nint GetItemDropTarget(string path, nint owner) =>
        GetItemObject(path, owner, typeof(IFileDropTarget).GUID);

    internal static bool IsApplication(string path, nint owner)
    {
        if (path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            // IShellLinkW::GetPath reads the stored target without resolving missing shortcuts.
            nint link = GetItemObject(path, owner, new Guid("000214F9-0000-0000-C000-000000000046"));
            try
            {
                var getPath = (delegate* unmanaged[Stdcall]<nint, char*, int, nint, uint, int>)(*(nint**)link)[3];
                char* buffer = stackalloc char[260];
                if (getPath(link, buffer, 260, 0, 0) != 0) return false;
                path = new string(buffer);
            }
            finally { ComVtbl.Release(link); }
        }
        return path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(path);
    }

    internal static nint FileData(string path, nint owner) => GetItemObject(path, owner, DataObjectId);

    private static nint GetItemObject(string path, nint owner, Guid iid)
    {
        int hr = DesktopShellItem.ParseDisplayName(path, 0, out nint pidl, 0, out _);
        if (hr < 0) throw new DesktopShellException("SHParseDisplayName", hr);
        try
        {
            hr = SHBindToParent(pidl, in NativeMethods.IID_IShellFolder, out nint folder, out nint child);
            if (hr < 0) throw new DesktopShellException("SHBindToParent", hr);
            try { return GetUiObject(folder, owner, 1, &child, iid); }
            finally { ComVtbl.Release(folder); }
        }
        finally { ShellPidl.Free(pidl); }
    }

    public static bool CreateFolder(string directory, string name, nint owner) =>
        CreateFolder(directory, name, owner, null);

    public static string? CreateFolderWithPath(string directory, string name, nint owner)
    {
        using var results = new FileOperationResults();
        return CreateFolder(directory, name, owner, results) ? results.Paths.FirstOrDefault() : null;
    }

    private static bool CreateFolder(string directory, string name, nint owner, FileOperationResults? results)
    {
        Guid itemId = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        const uint renameOnCollision = 0x0008, addUndoRecord = 0x20000000, directoryAttribute = 0x10;
        nint operation = CreateFileOperation(owner, renameOnCollision | addUndoRecord);
        nint folder = 0;
        try
        {
            Check(SHCreateItemFromParsingName(directory, 0, in itemId, out folder), "SHCreateItemFromParsingName");
            var create = (delegate* unmanaged[Stdcall]<nint, nint, uint, char*, char*, nint, int>)(*(nint**)operation)[20];
            fixed (char* folderName = name)
                Check(create(operation, folder, directoryAttribute, folderName, null, results?.Pointer ?? 0), "IFileOperation::NewItem");
            return PerformFileOperation(operation);
        }
        finally
        {
            ComVtbl.Release(folder);
            ComVtbl.Release(operation);
        }
    }

    public static bool RenameFile(string path, string name, nint owner)
    {
        Guid itemId = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
        nint operation = CreateFileOperation(owner, 0x20000000); // FOFX_ADDUNDORECORD
        nint item = 0;
        try
        {
            Check(SHCreateItemFromParsingName(path, 0, in itemId, out item), "SHCreateItemFromParsingName");
            var rename = (delegate* unmanaged[Stdcall]<nint, nint, char*, nint, int>)(*(nint**)operation)[12];
            fixed (char* destination = name)
                Check(rename(operation, item, destination, 0), "IFileOperation::RenameItem");
            return PerformFileOperation(operation);
        }
        finally
        {
            ComVtbl.Release(item);
            ComVtbl.Release(operation);
        }
    }

    public bool DeleteSelection(IReadOnlyList<string> names, nint owner)
        => DeleteSelection(names, owner, permanent: false);

    public bool DeleteSelection(IReadOnlyList<string> names, nint owner, bool permanent, IReadOnlyList<ReadOnlyMemory<byte>>? expectedIds = null)
    {
        Guid arrayId = new("B63EA76D-1F85-456F-A19C-48159EFA858B");
        nint data = GetSelectionObject(names, owner, DataObjectId, expectedIds: expectedIds);
        nint items = 0, operation = 0;
        try
        {
            Check(SHCreateShellItemArrayFromDataObject(data, in arrayId, out items),
                "SHCreateShellItemArrayFromDataObject");
            const uint recycle = 0x20000000 | 0x00080000; // ADDUNDORECORD | RECYCLEONDELETE
            operation = CreateFileOperation(owner, 0x4000 | (permanent ? 0 : recycle)); // WANTNUKEWARNING
            var delete = (delegate* unmanaged[Stdcall]<nint, nint, int>)(*(nint**)operation)[19];
            Check(delete(operation, items), "IFileOperation::DeleteItems");
            return PerformFileOperation(operation);
        }
        finally
        {
            ComVtbl.Release(operation);
            ComVtbl.Release(items);
            ComVtbl.Release(data);
        }
    }

    public string? RenameShellItem(string parsingName, string name, nint owner)
    {
        EnsureUsable();
        using var enumeration = Enumerate(NativeMethods.SVGIO_ALLVIEW);
        nint pidl = enumeration.Items.FirstOrDefault(item =>
            string.Equals(item.ParsingName, parsingName, StringComparison.OrdinalIgnoreCase))?.ChildPidl ?? 0;
        if (pidl == 0) throw new InvalidOperationException("桌面项目已更改。请刷新后重试。");
        Check(SHGetDesktopFolder(out nint folder), "SHGetDesktopFolder");
        nint renamed = 0;
        try
        {
            var setName = (delegate* unmanaged[Stdcall]<nint, nint, nint, char*, uint, nint*, int>)(*(nint**)folder)[12];
            fixed (char* text = name)
                Check(setName(folder, owner, pidl, text, 0, &renamed), "IShellFolder::SetNameOf");
            return renamed != 0 ? ShellPidl.GetDesktopAbsoluteParsingName(renamed, out _) : null;
        }
        finally
        {
            ShellPidl.Free(renamed);
            ComVtbl.Release(folder);
        }
    }

    private static nint CreateFileOperation(nint owner, uint flags)
    {
        Guid classId = new("3AD05575-8857-4850-9277-11B85BDB8E09");
        Guid operationId = new("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8");
        Check(NativeMethods.CoCreateInstance(in classId, 0, 1, in operationId, out nint operation), "IFileOperation");
        try
        {
            nint* methods = *(nint**)operation;
            Check(((delegate* unmanaged[Stdcall]<nint, nint, int>)methods[9])(operation, owner),
                "IFileOperation::SetOwnerWindow");
            Check(((delegate* unmanaged[Stdcall]<nint, uint, int>)methods[5])(operation, flags),
                "IFileOperation::SetOperationFlags");
            return operation;
        }
        catch
        {
            ComVtbl.Release(operation);
            throw;
        }
    }

    private static bool PerformFileOperation(nint operation)
    {
        nint* methods = *(nint**)operation;
        int hr = ((delegate* unmanaged[Stdcall]<nint, int>)methods[21])(operation);
        if (hr == unchecked((int)0x800704C7)) return false;
        Check(hr, "IFileOperation::PerformOperations");
        int aborted = 0;
        Check(((delegate* unmanaged[Stdcall]<nint, int*, int>)methods[22])(operation, &aborted),
            "IFileOperation::GetAnyOperationsAborted");
        return aborted == 0;
    }

    private static void Check(int hr, string call)
    {
        if (hr < 0) throw new DesktopShellException(call, hr);
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetDesktopFolder(out nint folder);
    [LibraryImport("shell32.dll")]
    private static partial int SHCreateShellItemArrayFromDataObject(nint data, in Guid iid, out nint items);
    [LibraryImport("shell32.dll")]
    private static partial int SHBindToParent(nint pidl, in Guid iid, out nint folder, out nint child);
    [LibraryImport("shell32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int SHCreateItemFromParsingName(string path, nint bind, in Guid iid, out nint item);
}
