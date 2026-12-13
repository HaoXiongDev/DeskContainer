using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class DesktopIconCanvas : CompositionCanvas
{
    internal DesktopAutomation.Icon Automation { get; }

    internal DesktopIconCanvas(ApplicationHost host, DesktopIconLayer layer, string parsingName,
        DesktopAutomation automation)
    {
        Automation = automation.CreateIcon(
            () => layer.EnqueueAccessibleCommand(() => host.OpenAccessibleDesktopIcon(layer, parsingName)),
            add => layer.EnqueueAccessibleCommand(() => host.SelectAccessibleDesktopIcon(layer, parsingName, add, remove: false)),
            () => layer.EnqueueAccessibleCommand(() => host.SelectAccessibleDesktopIcon(layer, parsingName, add: false, remove: true)));
    }
}
