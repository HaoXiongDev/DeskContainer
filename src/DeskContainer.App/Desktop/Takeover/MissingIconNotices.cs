namespace DeskContainer.App;

internal sealed class MissingIconNotices
{
    private HashSet<string> _previous = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _notified = new(StringComparer.OrdinalIgnoreCase);

    // Only complete snapshots count. A returning shortcut can trigger a new notice if lost again.
    public (bool Recheck, int Count) Observe(IEnumerable<string> missing, IReadOnlySet<string> dismissed)
    {
        var current = missing.ToHashSet(StringComparer.OrdinalIgnoreCase);
        current.ExceptWith(dismissed);
        _notified.IntersectWith(current);
        bool recheck = false;
        int count = 0;
        foreach (string name in current)
        {
            if (_notified.Contains(name)) continue;
            if (!_previous.Contains(name)) recheck = true;
            else if (_notified.Add(name)) count++;
        }
        _previous = current;
        return (recheck, count);
    }

    public void Reset() => _previous.Clear();
}
