using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

public sealed partial class OleApartment : IDisposable
{
    private readonly int _thread = Environment.CurrentManagedThreadId;
    private bool _disposed;
    [LibraryImport("ole32.dll")] private static partial int OleInitialize(nint reserved);
    [LibraryImport("ole32.dll")] private static partial void OleUninitialize();

    public OleApartment()
    {
        int hr = OleInitialize(0);
        if (hr < 0) throw new DesktopShellException("OleInitialize", hr);
    }

    public void Dispose()
    {
        if (_disposed) return;
        if (_thread != Environment.CurrentManagedThreadId) throw new InvalidOperationException("OLE 必须在初始化线程释放。");
        _disposed = true;
        OleUninitialize();
    }
}
