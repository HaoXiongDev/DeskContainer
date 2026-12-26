namespace DeskContainer.Core;

public sealed record ShelfItem(string Value, bool IsFile, bool Manual, bool Current);

public sealed class ShelfStore
{
    public const int HistoryLimit = 30;
    private readonly List<ShelfItem> _items = [];
    public IReadOnlyList<ShelfItem> Items => _items;

    public void ClipboardChanged(IEnumerable<string> paths, string? text)
    {
        for (int i = 0; i < _items.Count; i++)
            if (_items[i].Current) _items[i] = _items[i] with { Current = false };
        if (!string.IsNullOrEmpty(text)) Add(text, false, false);
        else AddPaths(paths, false);

        int history = 0;
        _items.RemoveAll(item => !item.Manual && ++history > HistoryLimit);
    }

    public void Stage(IEnumerable<string> paths) => AddPaths(paths, true);

    private void AddPaths(IEnumerable<string> paths, bool manual)
    {
        foreach (string path in paths.Where(Path.IsPathFullyQualified).Distinct(StringComparer.OrdinalIgnoreCase).Reverse())
            Add(path, true, manual);
    }

    private void Add(string value, bool file, bool manual)
    {
        int index = _items.FindIndex(item => item.IsFile == file && string.Equals(item.Value, value,
            file ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        var previous = index < 0 ? null : _items[index];
        if (index >= 0) _items.RemoveAt(index);
        _items.Insert(0, new(value, file, manual || previous?.Manual == true, !manual || previous?.Current == true));
    }

    public void Remove(ShelfItem item) => _items.Remove(item);
    public void Clear() => _items.Clear();
}
