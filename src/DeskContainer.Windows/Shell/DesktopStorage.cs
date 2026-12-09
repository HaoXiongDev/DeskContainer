using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public static unsafe partial class DesktopStorage
{
    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    [LibraryImport("kernel32.dll", EntryPoint = "CreateFileW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial nint CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        nint lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        nint hTemplateFile);

    [LibraryImport("kernel32.dll")]
    private static partial int GetFileInformationByHandle(nint hFile, out ByHandleFileInformation lpFileInformation);

    [LibraryImport("kernel32.dll")]
    private static partial int CloseHandle(nint hObject);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalUnlock(nint hMem);

    public static bool TryReadFileId(string filePath, out uint volumeSerialNumber, out ulong fileIndex)
    {
        volumeSerialNumber = 0;
        fileIndex = 0;
        const uint FileShareAll = 1 | 2 | 4;
        const uint OpenExisting = 3;
        const uint FileFlagBackupSemantics = 0x02000000;

        nint handle = CreateFile(filePath, 0, FileShareAll, 0, OpenExisting, FileFlagBackupSemantics, 0);
        if (handle == 0 || handle == -1) return false;

        try
        {
            if (GetFileInformationByHandle(handle, out var info) == 0) return false;
            volumeSerialNumber = info.VolumeSerialNumber;
            fileIndex = ((ulong)info.FileIndexHigh << 32) | info.FileIndexLow;
            return true;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    public static string[] ReadShellIdListParsingNames(nint hGlobal)
    {
        if (hGlobal == 0) return [];
        nint locked = GlobalLock(hGlobal);
        if (locked == 0) return [];

        try
        {
            byte* basePointer = (byte*)locked;
            uint count = *(uint*)basePointer;
            if (count == 0 || count > 65536) return [];

            uint* offsets = (uint*)(basePointer + sizeof(uint));
            nint parentPidl = (nint)(basePointer + offsets[0]);
            var names = new List<string>(checked((int)count));

            for (uint index = 0; index < count; index++)
            {
                nint childPidl = (nint)(basePointer + offsets[index + 1]);
                nint absolutePidl = ShellPidl.Combine(parentPidl, childPidl);
                if (absolutePidl == 0) continue;

                try
                {
                    string? parsingName = ShellPidl.GetDesktopAbsoluteParsingName(absolutePidl, out _);
                    if (!string.IsNullOrWhiteSpace(parsingName)) names.Add(parsingName);
                }
                finally
                {
                    ShellPidl.Free(absolutePidl);
                }
            }

            return names.ToArray();
        }
        finally
        {
            GlobalUnlock(hGlobal);
        }
    }
}
