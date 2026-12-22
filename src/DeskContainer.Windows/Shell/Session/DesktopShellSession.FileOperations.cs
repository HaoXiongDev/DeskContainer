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
        Guid shortcutClass = new("00021401-0000-0000-C000-000000000046");
        Guid shortcutId = new("000214F9-0000-0000-C000-000000000046");
        Guid persistId = new("0000010B-0000-0000-C000-000000000046");
        Check(NativeMethods.CoCreateInstance(in shortcutClass, 0, 1, in shortcutId, out nint link), "IShellLinkW");
        nint persist = 0;
        string temporary = Path.Combine(directory, $".DeskContainer-{Guid.NewGuid():N}.lnk");
        try
        {
            var setPath = (delegate* unmanaged[Stdcall]<nint, char*, int>)(*(nint**)link)[20];
            fixed (char* target = path) Check(setPath(link, target), "IShellLinkW::SetPath");
            Check(ComVtbl.QueryInterface(link, persistId, out persist), "IPersistFile");
            var save = (delegate* unmanaged[Stdcall]<nint, char*, int, int>)(*(nint**)persist)[6];
            fixed (char* output = temporary) Check(save(persist, output, 0), "IPersistFile::Save");

            string name = Directory.Exists(path) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
            for (int number = 1; ; number++)
            {
                string suffix = number == 1 ? "" : $" ({number})";
                string destination = Path.Combine(directory, $"{name} - 快捷方式{suffix}.lnk");
                // Move without overwrite protects against another process creating the chosen name.
                try { File.Move(temporary, destination); return; }
                catch (IOException) when (File.Exists(destination) || Directory.Exists(destination)) { }
            }
        }
        finally
        {
            ComVtbl.Release(persist);
            ComVtbl.Release(link);
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
