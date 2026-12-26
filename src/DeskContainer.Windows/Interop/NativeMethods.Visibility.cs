using System.Runtime.InteropServices;

namespace DeskContainer.Windows.Interop;

internal static partial class NativeMethods
{
    [LibraryImport("user32.dll")]
    public static partial uint GetWindowThreadProcessId(nint window, out uint processId);

    // Avoid building a managed process snapshot on every desktop visibility check.
    [LibraryImport("kernel32.dll")]
    internal static partial int ProcessIdToSessionId(uint processId, out int sessionId);
}
