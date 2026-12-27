namespace DeskContainer.Core;

public sealed record ShelfItem(string Value);

public sealed class ShelfStore
{
    private readonly List<ShelfItem> _items = [];
    public IReadOnlyList<ShelfItem> Items => _items;

    public void Stage(IEnumerable<string> paths)
    {
        var incoming = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var batch = new List<ShelfItem>();
        foreach (string path in paths)
            if (Path.IsPathFullyQualified(path) && incoming.Add(path))
                batch.Add(new(path));

        if (batch.Count == 0) return;
        _items.RemoveAll(item => incoming.Contains(item.Value));
        _items.InsertRange(0, batch);
    }

    public void Remove(ShelfItem item) => _items.Remove(item);
    public void Clear() => _items.Clear();
}
