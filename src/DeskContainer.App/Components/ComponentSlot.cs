using DeskContainer.Core;

namespace DeskContainer.App.Components;

internal sealed class ComponentSlot(IDesktopComponent component) : IDisposable
{
    private IDisposable? _instance;

    public string MenuLabel => (_instance is null ? "开启" : "关闭") + component.Name;

    public void Toggle()
    {
        if (_instance is null) _instance = component.Start();
        else Dispose();
    }

    public void Dispose()
    {
        var instance = _instance;
        _instance = null;
        instance?.Dispose();
    }
}
