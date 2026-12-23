using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public sealed unsafe partial class DesktopShellSession
{
    private static readonly Guid ShellItemId = new("43826D1E-E718-42EE-BC55-A1E261C37BFE");
    private const uint RecordUndo = 0x20000000, RenameOnCollision = 0x0008;

    public static bool RenameFiles(IReadOnlyList<(string Path, string Name)> items, nint owner)
    {
        if (items.Count == 0) return false;
        nint operation = CreateFileOperation(owner, RecordUndo | RenameOnCollision);
        try
        {
            var queue = (delegate* unmanaged[Stdcall]<nint, nint, char*, nint, int>)(*(nint**)operation)[12];
            foreach (var (path, name) in items)
            {
                Check(SHCreateItemFromParsingName(path, 0, in ShellItemId, out nint item), "SHCreateItemFromParsingName");
                try
                {
                    fixed (char* destination = name) Check(queue(operation, item, destination, 0), "IFileOperation::RenameItem");
                }
                finally { ComVtbl.Release(item); }
            }
            return PerformFileOperation(operation);
        }
        finally { ComVtbl.Release(operation); }
    }

    internal static bool TransferFiles(IReadOnlyList<string> paths, string directory, bool move, nint owner,
        FileOperationResults? results = null)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        bool sameDirectory(string path) => comparer.Equals(Path.GetDirectoryName(path), directory);
        bool needsCopyName = !move && paths.Any(sameDirectory);
        nint operation = CreateFileOperation(owner, RecordUndo | (needsCopyName ? RenameOnCollision : 0));
        nint destination = 0;
        try
        {
            Check(SHCreateItemFromParsingName(directory, 0, in ShellItemId, out destination), "SHCreateItemFromParsingName");
            var queue = (delegate* unmanaged[Stdcall]<nint, nint, nint, char*, nint, int>)(*(nint**)operation)[move ? 14 : 16];
            bool queued = false;
            foreach (string path in paths)
            {
                if (move && sameDirectory(path))
                {
                    results?.Paths.Add(path);
                    continue;
                }
                Check(SHCreateItemFromParsingName(path, 0, in ShellItemId, out nint source), "SHCreateItemFromParsingName");
                try { Check(queue(operation, source, destination, null, results?.Pointer ?? 0), move ? "IFileOperation::MoveItem" : "IFileOperation::CopyItem"); }
                finally { ComVtbl.Release(source); }
                queued = true;
            }
            return queued && PerformFileOperation(operation);
        }
        finally
        {
            ComVtbl.Release(destination);
            ComVtbl.Release(operation);
        }
    }

    internal static void CreateShortcut(string directory, string path)
    {
        nint data = GetItemObject(path, 0, DataObjectId);
        try
        {
            const uint link = 4, controlShiftLeftButton = 0x0D;
            var (hr, effect) = ShellTransfer.DropIntoFolder(data, 0, directory, controlShiftLeftButton, default, link);
            Check(hr, "IDropTarget::Drop");
            if ((effect & link) == 0) throw new InvalidOperationException("Windows 未接受创建快捷方式的请求。");
        }
        finally { ComVtbl.Release(data); }
    }
}
