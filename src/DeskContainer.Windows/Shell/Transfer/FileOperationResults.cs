using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace DeskContainer.Windows;

[GeneratedComInterface]
[Guid("04B0F1A7-9490-44BC-96E1-4296A31252E2")]
internal partial interface IFileOperationProgressSink
{
    [PreserveSig] int StartOperations();
    [PreserveSig] int FinishOperations(int result);
    [PreserveSig] int PreRenameItem(uint flags, nint item, nint name);
    [PreserveSig] int PostRenameItem(uint flags, nint item, nint name, int result, nint created);
    [PreserveSig] int PreMoveItem(uint flags, nint item, nint folder, nint name);
    [PreserveSig] int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created);
    [PreserveSig] int PreCopyItem(uint flags, nint item, nint folder, nint name);
    [PreserveSig] int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created);
    [PreserveSig] int PreDeleteItem(uint flags, nint item);
    [PreserveSig] int PostDeleteItem(uint flags, nint item, int result, nint created);
    [PreserveSig] int PreNewItem(uint flags, nint folder, nint name);
    [PreserveSig] int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created);
    [PreserveSig] int UpdateProgress(uint total, uint completed);
    [PreserveSig] int ResetTimer();
    [PreserveSig] int PauseTimer();
    [PreserveSig] int ResumeTimer();
}

// Per-item callbacks supply the actual destination, including names chosen by Explorer on collision.
[GeneratedComClass]
internal sealed unsafe partial class FileOperationResults : IFileOperationProgressSink, IDisposable
{
    private void* _pointer;
    internal List<string> Paths { get; } = [];
    internal nint Pointer
    {
        get
        {
            if (_pointer == null) _pointer = ComInterfaceMarshaller<IFileOperationProgressSink>.ConvertToUnmanaged(this);
            return (nint)_pointer;
        }
    }

    public void Dispose()
    {
        if (_pointer != null) ComInterfaceMarshaller<IFileOperationProgressSink>.Free(_pointer);
        _pointer = null;
    }

    private int Record(int result, nint item)
    {
        if (result < 0 || item == 0) return 0;
        // IShellItem is borrowed for this call. Only the SIGDN_FILESYSPATH string is ours.
        var getName = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)(*(nint**)item)[5];
        nint path = 0;
        if (getName(item, 0x80058000, &path) >= 0 && path != 0)
        {
            try { Paths.Add(Marshal.PtrToStringUni(path)!); }
            finally { Marshal.FreeCoTaskMem(path); }
        }
        return 0;
    }

    public int StartOperations() => 0;
    public int FinishOperations(int result) => 0;
    public int PreRenameItem(uint flags, nint item, nint name) => 0;
    public int PostRenameItem(uint flags, nint item, nint name, int result, nint created) => 0;
    public int PreMoveItem(uint flags, nint item, nint folder, nint name) => 0;
    public int PostMoveItem(uint flags, nint item, nint folder, nint name, int result, nint created) => Record(result, created);
    public int PreCopyItem(uint flags, nint item, nint folder, nint name) => 0;
    public int PostCopyItem(uint flags, nint item, nint folder, nint name, int result, nint created) => Record(result, created);
    public int PreDeleteItem(uint flags, nint item) => 0;
    public int PostDeleteItem(uint flags, nint item, int result, nint created) => 0;
    public int PreNewItem(uint flags, nint folder, nint name) => 0;
    public int PostNewItem(uint flags, nint folder, nint name, nint template, uint attributes, int result, nint created) => Record(result, created);
    public int UpdateProgress(uint total, uint completed) => 0;
    public int ResetTimer() => 0;
    public int PauseTimer() => 0;
    public int ResumeTimer() => 0;
}
