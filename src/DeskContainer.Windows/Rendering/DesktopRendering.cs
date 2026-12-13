using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Composition;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.Core;
using Microsoft.UI.Dispatching;

namespace DeskContainer.Windows;

public static class DesktopRendering
{
    [ThreadStatic] private static RenderContext? _context;

    internal static RenderContext Context => _context ??= new();
    public static void Initialize() => _ = Context;

    internal sealed class RenderContext
    {
        private readonly DispatcherQueueController? _queueController;
        internal DispatcherQueue Queue { get; }
        internal CompositorController Controller { get; }
        internal Compositor Compositor => Controller.Compositor;
        internal CanvasDevice Device { get; }
        internal CompositionGraphicsDevice Graphics { get; }

        internal RenderContext()
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            if (DispatcherQueue.GetForCurrentThread() is { } queue)
            {
                Queue = queue;
            }
            else
            {
                _queueController = DispatcherQueueController.CreateOnCurrentThread();
                Queue = _queueController.DispatcherQueue;
            }

            Controller = new CompositorController();
            Controller.CommitNeeded += (_, _) => Controller.Commit();
            Device = CanvasDevice.GetSharedDevice();
            Graphics = CanvasComposition.CreateCompositionGraphicsDevice(Compositor, Device);
        }
    }
}
