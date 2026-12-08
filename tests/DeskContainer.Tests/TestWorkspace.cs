using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.Tests;

internal sealed class TestWorkspace : IDisposable
{
    public string Root { get; }
    public string DataDirectory { get; }
    public LayoutStore LayoutStore { get; }

    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "DeskContainer.Tests", Guid.NewGuid().ToString("N"));
        DataDirectory = Path.Combine(Root, "AppData");
        Directory.CreateDirectory(DataDirectory);
        LayoutStore = new LayoutStore(DataDirectory);
    }

    public static DesktopLayout CreateLayoutWithGroup(out DesktopGroup group)
    {
        group = new DesktopGroup
        {
            Id = Guid.NewGuid(),
            Title = "测试分组",
            MonitorId = "DISPLAY1",
            X = 40,
            Y = 40,
            Width = 420,
            Height = 340,
        };
        return new DesktopLayout { Groups = [group] };
    }

    public void Dispose()
    {
        if (!Directory.Exists(Root)) return;
        try { Directory.Delete(Root, recursive: true); }
        catch { }
    }
}
