using System.Numerics;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

// Windows.UI.Composition WinRT ABI. The slot numbers refer to the Windows SDK interfaces.
public sealed unsafe partial class DockComposition : IDisposable
{
    private static readonly Guid DesktopInteropId = new("29E691FA-4567-4DCA-B319-D0F207EB6807");
    private static readonly Guid CompositorId = new("B403CA50-7F8C-4E83-985F-CC45060036D8");
    private static readonly Guid HostBrushFactoryId = new("C9DD8EF0-6EB1-4E3C-A658-675D9C64D4AB");
    private static readonly Guid BrushId = new("AB0D7608-30C0-40E9-B568-B60A6BD1FB46");
    private static readonly Guid TargetId = new("A1BEA8BA-D726-4663-8129-6B5E7927FFA6");
    private static readonly Guid VisualId = new("117E202D-A859-4C89-873B-C2AA566788E3");
    private static readonly Guid GeometryFactoryId = new("48EA31AD-7FCD-4076-A79C-90CC4B852C9B");
    private static readonly Guid ClipFactoryId = new("7A38B2BD-CEC8-4EEB-830F-D8D07AEDEBC3");
    private static readonly Guid GeometryId = new("E985217C-6A17-4207-ABD8-5FD3DD612A9D");
    private static readonly Guid ClipId = new("1CCD2A52-CFC7-4ACE-9983-146BB8EB6A3C");
    private readonly nint _controller;
    private nint _compositor;

    public DockComposition()
    {
        Check(RoInitialize(0));
        try
        {
            Check(CreateDispatcherQueueController(new(12, 2, 0), out _controller));
            const string className = "Windows.UI.Composition.Compositor";
            Check(WindowsCreateString(className, (uint)className.Length, out nint name));
            try
            {
                Check(RoActivateInstance(name, out nint instance));
                try { _compositor = Query(instance, CompositorId); }
                finally { ComVtbl.Release(instance); }
            }
            finally { WindowsDeleteString(name); }
        }
        catch
        {
            ReleaseController();
            RoUninitialize();
            throw;
        }
    }

    public Surface Attach(nint window)
    {
        ObjectDisposedException.ThrowIf(_compositor == 0, this);
        const uint useHostBackdropBrush = 17;
        uint enabled = 1;
        Check(Win32.DwmSetWindowAttribute(window, useHostBackdropBrush, in enabled, sizeof(uint)));
        nint desktop = 0, rawTarget = 0, target = 0, sprite = 0, visual = 0, factory = 0, rawBrush = 0, brush = 0;
        nint roundedRectangle = 0;
        try
        {
            desktop = Query(_compositor, DesktopInteropId);
            // ICompositorDesktopInterop::CreateDesktopWindowTarget.
            var createTarget = (delegate* unmanaged[Stdcall]<nint, nint, int, nint*, int>)Slot(desktop, 3);
            Check(createTarget(desktop, window, 1, &rawTarget));
            target = Query(rawTarget, TargetId);
            sprite = Create(_compositor, 22); // ICompositor::CreateSpriteVisual
            visual = Query(sprite, VisualId);
            factory = Query(_compositor, HostBrushFactoryId);
            rawBrush = Create(factory, 6); // ICompositor3::CreateHostBackdropBrush
            brush = Query(rawBrush, BrushId);
            PutObject(sprite, 7, brush); // ISpriteVisual::put_Brush
            roundedRectangle = AttachRoundedClip(visual);
            PutObject(target, 7, visual); // ICompositionTarget::put_Root
            var surface = new Surface(target, visual, roundedRectangle);
            target = visual = roundedRectangle = 0;
            return surface;
        }
        finally
        {
            ComVtbl.Release(roundedRectangle);
            ComVtbl.Release(brush);
            ComVtbl.Release(rawBrush);
            ComVtbl.Release(factory);
            ComVtbl.Release(visual);
            ComVtbl.Release(sprite);
            ComVtbl.Release(target);
            ComVtbl.Release(rawTarget);
            ComVtbl.Release(desktop);
        }
    }

    private nint AttachRoundedClip(nint visual)
    {
        nint geometryFactory = 0, clipFactory = 0, roundedRectangle = 0, geometry = 0, rawClip = 0, clip = 0;
        try
        {
            geometryFactory = Query(_compositor, GeometryFactoryId);
            roundedRectangle = Create(geometryFactory, 20); // ICompositor5::CreateRoundedRectangleGeometry
            geometry = Query(roundedRectangle, GeometryId);
            clipFactory = Query(_compositor, ClipFactoryId);
            // ICompositor6::CreateGeometricClipWithGeometry.
            var createClip = (delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(clipFactory, 7);
            Check(createClip(clipFactory, geometry, &rawClip));
            clip = Query(rawClip, ClipId);
            var setBorderMode = (delegate* unmanaged[Stdcall]<nint, int, int>)Slot(visual, 11);
            Check(setBorderMode(visual, 1)); // IVisual::put_BorderMode, Soft
            PutObject(visual, 15, clip); // IVisual::put_Clip
            nint result = roundedRectangle;
            roundedRectangle = 0;
            return result;
        }
        finally
        {
            ComVtbl.Release(clip);
            ComVtbl.Release(rawClip);
            ComVtbl.Release(clipFactory);
            ComVtbl.Release(geometry);
            ComVtbl.Release(roundedRectangle);
            ComVtbl.Release(geometryFactory);
        }
    }

    public void Dispose()
    {
        if (_compositor == 0) return;
        ComVtbl.Release(_compositor);
        _compositor = 0;
        ReleaseController();
        RoUninitialize();
    }

    private void ReleaseController()
    {
        if (_controller == 0) return;
        // ShutdownQueueAsync schedules teardown on the owning thread's message loop.
        var shutdown = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(_controller, 7);
        nint action = 0;
        shutdown(_controller, &action);
        ComVtbl.Release(action);
        ComVtbl.Release(_controller);
    }

    public sealed class Surface : IDisposable
    {
        private nint _target;
        private readonly nint _visual;
        private readonly nint _roundedRectangle;

        internal Surface(nint target, nint visual, nint roundedRectangle)
        {
            _target = target;
            _visual = visual;
            _roundedRectangle = roundedRectangle;
        }

        public void Resize(int width, int height) => Resize(width, height, 0);

        public void Resize(int width, int height, int radius)
        {
            ObjectDisposedException.ThrowIf(_target == 0, this);
            PutVector(_visual, 36, new(width, height)); // IVisual::put_Size
            PutVector(_roundedRectangle, 11, new(width, height)); // ICompositionRoundedRectangleGeometry::put_Size
            PutVector(_roundedRectangle, 7, new(radius)); // ICompositionRoundedRectangleGeometry::put_CornerRadius
        }

        public void Dispose()
        {
            if (_target == 0) return;
            var putRoot = (delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_target, 7);
            putRoot(_target, 0);
            ComVtbl.Release(_roundedRectangle);
            ComVtbl.Release(_visual);
            ComVtbl.Release(_target);
            _target = 0;
        }
    }

    private static nint Query(nint instance, Guid iid)
    {
        Check(ComVtbl.QueryInterface(instance, iid, out nint value));
        return value;
    }

    private static nint Create(nint factory, int slot)
    {
        var create = (delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(factory, slot);
        nint result = 0;
        Check(create(factory, &result));
        return result;
    }

    private static void PutObject(nint instance, int slot, nint value)
    {
        var put = (delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(instance, slot);
        Check(put(instance, value));
    }

    private static nint Slot(nint instance, int slot) => (*(nint**)instance)[slot];

    private static void PutVector(nint instance, int slot, Vector2 value)
    {
        var put = (delegate* unmanaged[Stdcall]<nint, Vector2, int>)Slot(instance, slot);
        Check(put(instance, value));
    }

    private static void Check(int hr)
    {
        if (hr < 0) throw new DesktopShellException("Windows Composition", hr);
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly record struct QueueOptions(uint Size, int ThreadType, int ApartmentType);

    [LibraryImport("combase.dll")] private static partial int RoInitialize(uint kind);
    [LibraryImport("combase.dll")] private static partial void RoUninitialize();
    [LibraryImport("combase.dll")] private static partial int RoActivateInstance(nint className, out nint instance);
    [LibraryImport("combase.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int WindowsCreateString(string value, uint length, out nint result);
    [LibraryImport("combase.dll")] private static partial int WindowsDeleteString(nint value);
    [LibraryImport("CoreMessaging.dll")]
    private static partial int CreateDispatcherQueueController(QueueOptions options, out nint controller);
}
