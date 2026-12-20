using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeskContainer.Tests;

internal sealed unsafe partial class TestActivationContext : IDisposable
{
    private readonly nint _context;
    private readonly nuint _cookie;

    internal TestActivationContext()
    {
        string manifest = Path.Combine(AppContext.BaseDirectory, "DeskContainer.Tests.manifest");
        fixed (char* path = manifest)
        {
            var config = new ActivationContext { Size = (uint)sizeof(ActivationContext), Source = path };
            _context = CreateActCtx(in config);
        }
        if (_context == -1) throw new Win32Exception(Marshal.GetLastPInvokeError());
        if (ActivateActCtx(_context, out _cookie) != 0) return;
        int error = Marshal.GetLastPInvokeError();
        ReleaseActCtx(_context);
        throw new Win32Exception(error);
    }

    public void Dispose()
    {
        DeactivateActCtx(0, _cookie);
        ReleaseActCtx(_context);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ActivationContext
    {
        public uint Size, Flags;
        public char* Source;
        public ushort ProcessorArchitecture, Language;
        public nint AssemblyDirectory, ResourceName, ApplicationName, Module;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateActCtxW", SetLastError = true)]
    private static partial nint CreateActCtx(in ActivationContext activationContext);
    [LibraryImport("kernel32.dll", SetLastError = true)] private static partial int ActivateActCtx(nint context, out nuint cookie);
    [LibraryImport("kernel32.dll")] private static partial int DeactivateActCtx(uint flags, nuint cookie);
    [LibraryImport("kernel32.dll")] private static partial void ReleaseActCtx(nint context);
}
