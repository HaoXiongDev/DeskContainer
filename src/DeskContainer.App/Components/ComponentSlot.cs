using DeskContainer.Core;

namespace DeskContainer.App.Components;

internal sealed class ComponentSlot(IDesktopComponent component) : IDisposable
{
    public IDisposable? Instance { get; private set; }

    public IDisposable? SetEnabled(bool enabled)
    {
        if (enabled) Instance ??= component.Start();
        else Dispose();
        return Instance;
    }

    public void Dispose()
    {
        var instance = Instance;
        Instance = null;
        instance?.Dispose();
    }
}
