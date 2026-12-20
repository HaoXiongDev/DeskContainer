using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class ApplicationHost
{
    private bool CanRenameDesktopBatch(string[] names) => names.Length > 1 &&
        _takeoverRead is { } read && names.All(name => Path.IsPathFullyQualified(name) && read.Items[name].Identity.HasValue);

    private void RenameDesktopBatch(string[] paths, nint owner, Win32.Point point)
    {
        RunOperation(async () =>
        {
            int generation = _takeoverGeneration;
            var read = _takeoverRead!;
            var anchor = new Win32.Rect(point.X, point.Y, 1, 1);
            if (GroupTitleDialog.Show("", _light, anchor, "批量重命名", "输入新名称，自动保留扩展名并编号") is not { } name ||
                generation != _takeoverGeneration || _closeRequested) return;
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or ".." || name.EndsWith('.'))
                throw new InvalidOperationException("名称包含 Windows 文件名不允许的字符。");

            var plan = new List<(string Path, string Name)>(paths.Length);
            var reserved = new HashSet<string>(DesktopNames);
            int number = 0;
            foreach (string path in paths)
            {
                if (read.Items[path].Identity is not { } identity ||
                    !DesktopStorage.TryReadFileId(path, out uint volume, out ulong index) ||
                    volume != identity.Volume || index != identity.FileIndex)
                    throw new InvalidOperationException("选区中的项目已变化，请刷新桌面后重试。");

                string parent = Path.GetDirectoryName(path)!;
                string extension = Directory.Exists(path) ? "" : Path.GetExtension(path);
                string destination;
                string candidate;
                // Reserve existing names before Shell runs the whole selection as a single operation.
                do
                {
                    candidate = $"{name} ({++number}){extension}";
                    destination = Path.Combine(parent, candidate);
                } while (File.Exists(destination) || Directory.Exists(destination) || !reserved.Add(destination));
                plan.Add((path, candidate));
            }

            DesktopShellSession.RenameFiles(plan, owner);
            await RefreshTakeover(reload: true, refreshView: true);
        });
    }
}
