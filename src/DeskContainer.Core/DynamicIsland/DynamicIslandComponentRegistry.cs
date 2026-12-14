namespace DeskContainer.Core.DynamicIsland;

public sealed record DynamicIslandComponentRegistration(
    DynamicIslandComponentDescriptor Descriptor,
    Func<IDynamicIslandComponent> Factory);

public sealed class DynamicIslandComponentRegistry
{
    private readonly Lock _gate = new();
    private readonly List<DynamicIslandComponentRegistration> _entries = [];

    public static DynamicIslandComponentRegistry Default { get; } = new();

    public bool Register(DynamicIslandComponentDescriptor descriptor, Func<IDynamicIslandComponent> factory)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(factory);
        if (string.IsNullOrWhiteSpace(descriptor.Id))
        {
            throw new ArgumentException("组件 Id 不能为空。", nameof(descriptor));
        }

        lock (_gate)
        {
            if (_entries.Any(existing => string.Equals(existing.Descriptor.Id, descriptor.Id, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }

            _entries.Add(new DynamicIslandComponentRegistration(descriptor, factory));
            return true;
        }
    }

    public IReadOnlyList<DynamicIslandComponentRegistration> GetRegistrations()
    {
        lock (_gate)
        {
            return _entries.ToArray();
        }
    }

    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }
}
