using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

internal static partial class ShellTransfer
{
    private static readonly Guid DataObject = new("0000010E-0000-0000-C000-000000000046");

    internal static Task<T> Run<T>(Func<T> transfer)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = new Thread(() =>
        {
            try
            {
                T value;
                using (var apartment = new OleApartment()) value = transfer();
                result.SetResult(value);
            }
            catch (Exception error) { result.SetException(error); }
        }) { Name = "Desktop file transfer" };
        worker.SetApartmentState(ApartmentState.STA);
        worker.Start();
        return result.Task;
    }

    // A synchronous OLE source needs the real result (especially for moves). Dispatch
    // desktop messages and incoming COM calls while the other STA owns the Shell UI.
    internal static T Wait<T>(Task<T> transfer)
    {
        using var ready = ((IAsyncResult)transfer).AsyncWaitHandle;
        int? quit = null;
        while (!transfer.IsCompleted)
        {
            uint result = MsgWaitForMultipleObjectsEx(1, ready.SafeWaitHandle.DangerousGetHandle(),
                uint.MaxValue, 0x04FF, 4); // QS_ALLINPUT, MWMO_INPUTAVAILABLE
            if (result == 0) break;
            // Even on WAIT_FAILED, keep servicing COM and retain the agile reference until completion.
            if (result == uint.MaxValue) Thread.Sleep(10);
            while (!transfer.IsCompleted && Win32.PeekMessage(out var message, 0, 0, 0, 1) != 0)
            {
                if (message.Id == 0x12) { quit = (int)message.WParam; continue; }
                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
        }
        if (quit.HasValue) Win32.PostQuitMessage(quit.Value);
        return transfer.GetAwaiter().GetResult();
    }

    internal static bool TryMarshal(nint data, out nint reference) =>
        RoGetAgileReference(0, in DataObject, data, out reference) >= 0;

    internal static unsafe (int Result, uint Effect) Drop(nint reference, uint keys, Win32.Point point, uint allowed)
    {
        var resolve = (delegate* unmanaged[Stdcall]<nint, in Guid, out nint, int>)(*(nint**)reference)[3];
        Marshal.ThrowExceptionForHR(resolve(reference, in DataObject, out nint data));
        try { return DropIntoFolder(data, 0, null, keys, point, allowed); }
        finally { ComVtbl.Release(data); }
    }

    internal static (int Result, uint Effect) DropIntoFolder(nint data, nint owner, string? folder,
        uint keys, Win32.Point point, uint allowed)
    {
        var target = DesktopDropTarget.ResolveShellTarget(owner, folder);
        try
        {
            uint effect = allowed;
            int result = target.DragEnter(data, keys, point, ref effect);
            if (result < 0 || effect == 0)
            {
                target.DragLeave();
                return (result, 0);
            }
            effect = allowed;
            result = target.Drop(data, keys, point, ref effect);
            return (result, effect);
        }
        finally { ComRelease.FinalRelease(target); }
    }

    [LibraryImport("combase.dll")]
    private static partial int RoGetAgileReference(uint options, in Guid iid, nint instance, out nint reference);

    [LibraryImport("user32.dll")]
    private static partial uint MsgWaitForMultipleObjectsEx(uint count, in nint handle, uint timeout, uint mask, uint flags);
}
