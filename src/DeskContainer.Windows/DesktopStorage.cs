using System.ComponentModel;
using System.Runtime.InteropServices;
using DeskContainer.Windows.Interop;

namespace DeskContainer.Windows;

public static unsafe partial class DesktopStorage
{
    private static readonly Guid FolderIdDesktop = new("B4BFCC3A-DB2C-424C-B029-7FE99A87C641");
    private static readonly Guid FolderIdPublicDesktop = new("C4AA340D-F20F-4863-AFEF-F87EF2E6BA25");

    private const uint DriveFixed = 3;
    private const uint InvalidFileAttributes = 0xFFFFFFFF;
    private const uint FileAttributeReparsePoint = 0x00000400;
    private const uint CloudAttributesMask =
        0x00001000 | // FILE_ATTRIBUTE_OFFLINE
        0x00040000 | // FILE_ATTRIBUTE_RECALL_ON_OPEN
        0x00080000 | // FILE_ATTRIBUTE_PINNED
        0x00100000 | // FILE_ATTRIBUTE_UNPINNED
        0x00400000;  // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS

    private const uint IoReparseTagCloudMask = 0x0000F000;
    private const uint IoReparseTagCloudBase = 0x9000001A;
    private const uint IoReparseTagOneDrive = 0x80000021;

    private const int ShcneCreate = 0x00000002;
    private const int ShcneDelete = 0x00000004;
    private const int ShcneMkDir = 0x00000008;
    private const int ShcneRmDir = 0x00000010;
    private const uint ShcnfPathW = 0x0005;
    private const uint GmemMoveable = 0x0002;
    private const uint CopyFileFailIfExists = 0x00000001;
    private const uint RecycleOperationFlags =
        0x0004 |     // FOF_SILENT
        0x0010 |     // FOF_NOCONFIRMATION
        0x0040 |     // FOF_ALLOWUNDO
        0x0200 |     // FOF_NOCONFIRMMKDIR
        0x0400 |     // FOF_NOERRORUI
        0x00080000 | // FOFX_RECYCLEONDELETE
        0x00100000 | // FOFX_EARLYFAILURE
        0x20000000;  // FOFX_ADDUNDORECORD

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

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Win32FindData
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint Reserved0;
        public uint Reserved1;
        public fixed char FileName[260];
        public fixed char AlternateFileName[14];
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid rfid, uint dwFlags, nint hToken, out nint ppszPath);

    [LibraryImport("shell32.dll")]
    private static partial void SHChangeNotify(int wEventId, uint uFlags, char* dwItem1, char* dwItem2);

    [LibraryImport("kernel32.dll", EntryPoint = "GetDriveTypeW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetDriveType(string lpRootPathName);

    [LibraryImport("kernel32.dll", EntryPoint = "GetFileAttributesW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFileAttributes(string lpFileName);

    [LibraryImport("kernel32.dll", EntryPoint = "FindFirstFileW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint FindFirstFile(string lpFileName, out Win32FindData lpFindFileData);

    [LibraryImport("kernel32.dll")]
    private static partial int FindClose(nint hFindFile);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumePathNameW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetVolumePathName(string lpszFileName, char* lpszVolumePathName, uint cchBufferLength);

    [LibraryImport("kernel32.dll", EntryPoint = "GetVolumeNameForVolumeMountPointW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int GetVolumeNameForVolumeMountPoint(string lpszVolumeMountPoint, char* lpszVolumeName, uint cchBufferLength);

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

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int MoveFileEx(string lpExistingFileName, string lpNewFileName, uint dwFlags);

    [LibraryImport("kernel32.dll", EntryPoint = "CopyFileExW", StringMarshalling = StringMarshalling.Utf16, SetLastError = true)]
    private static partial int CopyFileEx(
        string lpExistingFileName,
        string lpNewFileName,
        nint lpProgressRoutine,
        nint lpData,
        nint pbCancel,
        uint dwCopyFlags);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint uFlags, nuint dwBytes);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint hMem);

    [LibraryImport("kernel32.dll")]
    private static partial int GlobalUnlock(nint hMem);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint hMem);

    public static string GetUserDesktopPath()
    {
        int hr = SHGetKnownFolderPath(in FolderIdDesktop, 0, 0, out nint pathPointer);
        if (hr < 0 || pathPointer == 0)
        {
            if (pathPointer != 0) NativeMethods.CoTaskMemFree(pathPointer);
            throw new DesktopShellException("SHGetKnownFolderPath(FOLDERID_Desktop)", hr);
        }

        try
        {
            string? path = Marshal.PtrToStringUni(pathPointer);
            if (string.IsNullOrWhiteSpace(path))
                throw new InvalidOperationException("无法获取当前用户桌面路径。");
            return Path.GetFullPath(path);
        }
        finally
        {
            NativeMethods.CoTaskMemFree(pathPointer);
        }
    }

    public static string? TryGetPublicDesktopPath()
    {
        int hr = SHGetKnownFolderPath(in FolderIdPublicDesktop, 0, 0, out nint pathPointer);
        if (hr < 0 || pathPointer == 0)
        {
            if (pathPointer != 0) NativeMethods.CoTaskMemFree(pathPointer);
            return null;
        }

        try
        {
            string? path = Marshal.PtrToStringUni(pathPointer);
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        }
        finally
        {
            NativeMethods.CoTaskMemFree(pathPointer);
        }
    }

    public static bool IsSyncedOrNetworkPath(string path, out string reason)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            reason = "路径为空";
            return true;
        }

        string fullPath = Path.GetFullPath(path);
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
        {
            reason = "桌面位于网络或非本地固定磁盘";
            return true;
        }

        string? root = Path.GetPathRoot(fullPath);
        if (string.IsNullOrEmpty(root) || GetDriveType(root) != DriveFixed)
        {
            reason = "桌面位于网络或非本地固定磁盘";
            return true;
        }

        if (IsCloudSyncRoot(fullPath))
        {
            reason = "桌面位于云同步目录";
            return true;
        }

        if (IsUnderOneDriveEnvPath(fullPath))
        {
            reason = "桌面位于 OneDrive 同步目录";
            return true;
        }

        if (HasCloudAttributesOrReparsePointInChain(fullPath, out reason))
        {
            return true;
        }

        reason = string.Empty;
        return false;
    }

    public static bool IsReparsePointOrCloudFile(string filePath)
    {
        uint attributes = GetFileAttributes(filePath);
        if (attributes == InvalidFileAttributes) return false;
        return (attributes & (FileAttributeReparsePoint | CloudAttributesMask)) != 0;
    }

    public static bool ContainsReparsePointOrCloudEntry(string directoryPath)
    {
        if (IsReparsePointOrCloudFile(directoryPath)) return true;

        var pending = new Stack<string>();
        pending.Push(directoryPath);
        while (pending.Count > 0)
        {
            string current = pending.Pop();
            foreach (string entry in Directory.EnumerateFileSystemEntries(current))
            {
                if (IsReparsePointOrCloudFile(entry)) return true;
                if (Directory.Exists(entry)) pending.Push(entry);
            }
        }

        return false;
    }

    public static bool AreOnSameVolume(string pathA, string pathB)
    {
        string? volumeA = ResolveVolumeIdentifier(pathA);
        string? volumeB = ResolveVolumeIdentifier(pathB);
        if (!string.IsNullOrEmpty(volumeA) && !string.IsNullOrEmpty(volumeB))
            return string.Equals(volumeA, volumeB, StringComparison.OrdinalIgnoreCase);

        string? rootA = Path.GetPathRoot(Path.GetFullPath(pathA));
        string? rootB = Path.GetPathRoot(Path.GetFullPath(pathB));
        return !string.IsNullOrEmpty(rootA) &&
               !string.IsNullOrEmpty(rootB) &&
               string.Equals(rootA, rootB, StringComparison.OrdinalIgnoreCase);
    }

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

    public static bool TryMoveFileSameVolume(string sourcePath, string targetPath, out int win32Error)
    {
        // dwFlags = 0 forbids cross-volume copy and forbids overwriting any existing file.
        if (MoveFileEx(sourcePath, targetPath, 0) != 0)
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastPInvokeError();
        return false;
    }

    public static bool TryCopyFileNoOverwrite(string sourcePath, string targetPath, out int win32Error)
    {
        if (CopyFileEx(sourcePath, targetPath, 0, 0, 0, CopyFileFailIfExists) != 0)
        {
            win32Error = 0;
            return true;
        }

        win32Error = Marshal.GetLastPInvokeError();
        return false;
    }

    public static bool TryMoveToRecycleBin(string path, out int hresult, out string? error)
    {
        string fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath) && !Directory.Exists(fullPath))
        {
            hresult = NativeMethods.E_FAIL;
            error = $"找不到待移入回收站的项目：{fullPath}";
            return false;
        }

        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return TryMoveToRecycleBinOnSta(fullPath, out hresult, out error);

        int threadHr = NativeMethods.E_FAIL;
        string? threadError = null;
        bool threadSuccess = false;
        var sta = new Thread(() =>
        {
            threadSuccess = TryMoveToRecycleBinOnSta(fullPath, out threadHr, out threadError);
        })
        {
            Name = "DeskContainer Recycle STA",
            IsBackground = true,
        };
        sta.SetApartmentState(ApartmentState.STA);
        sta.Start();
        sta.Join();

        hresult = threadHr;
        error = threadError;
        return threadSuccess;
    }

    private static bool TryMoveToRecycleBinOnSta(string fullPath, out int hresult, out string? error)
    {
        bool isDirectory = Directory.Exists(fullPath);
        int initHr = NativeMethods.CoInitializeEx(IntPtr.Zero, NativeMethods.COINIT_APARTMENTTHREADED);
        if (initHr < 0)
        {
            hresult = initHr;
            error = $"CoInitializeEx 失败 (0x{initHr:X8})";
            return false;
        }

        IntPtr fileOpPointer = IntPtr.Zero;
        IntPtr itemPointer = IntPtr.Zero;
        IFileOperation? fileOp = null;

        try
        {
            int hr = NativeMethods.CoCreateInstance(
                in NativeMethods.CLSID_FileOperation,
                IntPtr.Zero,
                NativeMethods.CLSCTX_ALL,
                in NativeMethods.IID_IFileOperation,
                out fileOpPointer);
            if (hr < 0 || fileOpPointer == IntPtr.Zero)
            {
                hresult = hr < 0 ? hr : NativeMethods.E_FAIL;
                error = $"无法创建 IFileOperation (0x{hresult:X8})";
                return false;
            }

            fileOp = ComInterfaceConverter.ToFileOperation(fileOpPointer);

            hr = fileOp.SetOperationFlags(RecycleOperationFlags);
            if (hr < 0)
            {
                hresult = hr;
                error = $"IFileOperation::SetOperationFlags 失败 (0x{hr:X8})";
                return false;
            }

            hr = NativeMethods.SHCreateItemFromParsingName(fullPath, IntPtr.Zero, in NativeMethods.IID_IShellItem, out itemPointer);
            if (hr < 0 || itemPointer == IntPtr.Zero)
            {
                hresult = hr < 0 ? hr : NativeMethods.E_FAIL;
                error = $"SHCreateItemFromParsingName 失败 (0x{hresult:X8})";
                return false;
            }

            hr = fileOp.DeleteItem(itemPointer, IntPtr.Zero);
            if (hr < 0)
            {
                hresult = hr;
                error = $"IFileOperation::DeleteItem 失败 (0x{hr:X8})";
                return false;
            }

            hr = fileOp.PerformOperations();
            int aborted = 0;
            int abortedHr = fileOp.GetAnyOperationsAborted(out aborted);
            if (hr < 0 || (abortedHr >= 0 && aborted != 0))
            {
                hresult = hr < 0 ? hr : NativeMethods.E_FAIL;
                error = aborted != 0 ? "移入回收站操作被中止或取消。" : $"移入回收站失败 (0x{hresult:X8})";
                return false;
            }

            if (File.Exists(fullPath) || Directory.Exists(fullPath))
            {
                hresult = NativeMethods.E_FAIL;
                error = "回收站操作返回成功，但原项目仍存在于磁盘。";
                return false;
            }

            NotifyShellEntryRemoved(fullPath, isDirectory);
            hresult = hr;
            error = null;
            return true;
        }
        finally
        {
            ComRelease.FinalRelease(fileOp);
            if (itemPointer != IntPtr.Zero) ComVtbl.Release(itemPointer);
            if (fileOpPointer != IntPtr.Zero) ComVtbl.Release(fileOpPointer);
            NativeMethods.CoUninitialize();
        }
    }

    public static void NotifyShellFileMoved(string sourcePath, string targetPath) =>
        NotifyShellChanged(sourcePath, targetPath, isDirectory: false);

    public static void NotifyShellChanged(string sourcePath, string targetPath, bool isDirectory)
    {
        NotifyShellEntryRemoved(sourcePath, isDirectory);
        NotifyShellEntryCreated(targetPath, isDirectory);
    }

    public static void NotifyShellEntryCreated(string path, bool isDirectory)
    {
        fixed (char* ptr = path)
            SHChangeNotify(isDirectory ? ShcneMkDir : ShcneCreate, ShcnfPathW, ptr, null);
    }

    public static void NotifyShellEntryRemoved(string path, bool isDirectory)
    {
        fixed (char* ptr = path)
            SHChangeNotify(isDirectory ? ShcneRmDir : ShcneDelete, ShcnfPathW, ptr, null);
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

    public static nint CreatePerformedDropEffectHandle(uint effect)
    {
        nint memory = GlobalAlloc(GmemMoveable, sizeof(uint));
        if (memory == 0) return 0;

        nint locked = GlobalLock(memory);
        if (locked == 0)
        {
            GlobalFree(memory);
            return 0;
        }

        try
        {
            *(uint*)locked = effect;
            return memory;
        }
        finally
        {
            GlobalUnlock(memory);
        }
    }

    public static void FreeGlobal(nint handle)
    {
        if (handle != 0) GlobalFree(handle);
    }

    public static string FormatWin32Error(int error) => new Win32Exception(error).Message;

    private static bool IsCloudSyncRoot(string path)
    {
        if (!NativeLibrary.TryLoad("cldapi.dll", out nint library)) return false;
        try
        {
            if (!NativeLibrary.TryGetExport(library, "CfGetSyncRootInfoByPath", out nint export)) return false;
            var getSyncRootInfo = (delegate* unmanaged[Stdcall]<char*, uint, void*, uint, uint*, int>)export;
            byte* buffer = stackalloc byte[64];
            uint returnedLength = 0;
            fixed (char* pathPointer = path)
            {
                int hr = getSyncRootInfo(pathPointer, 0, buffer, 64, &returnedLength);
                return hr >= 0;
            }
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    private static bool IsUnderOneDriveEnvPath(string fullPath)
    {
        string normalizedTarget = TrimTrailingSeparators(fullPath);
        foreach (string variable in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
        {
            string? syncRoot = Environment.GetEnvironmentVariable(variable);
            if (string.IsNullOrWhiteSpace(syncRoot)) continue;
            string normalizedRoot = TrimTrailingSeparators(Path.GetFullPath(syncRoot));
            if (string.Equals(normalizedTarget, normalizedRoot, StringComparison.OrdinalIgnoreCase))
                return true;

            string prefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
                ? normalizedRoot
                : normalizedRoot + Path.DirectorySeparatorChar;
            if (normalizedTarget.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static bool HasCloudAttributesOrReparsePointInChain(string fullPath, out string reason)
    {
        string? current = TrimTrailingSeparators(fullPath);
        string? root = Path.GetPathRoot(fullPath);
        while (!string.IsNullOrEmpty(current))
        {
            if (!string.IsNullOrEmpty(root) && string.Equals(current, TrimTrailingSeparators(root), StringComparison.OrdinalIgnoreCase))
                break;

            uint attributes = GetFileAttributes(current);
            if (attributes != InvalidFileAttributes)
            {
                if ((attributes & CloudAttributesMask) != 0)
                {
                    reason = "桌面目录包含云同步占位属性";
                    return true;
                }

                if ((attributes & FileAttributeReparsePoint) != 0 && IsCloudReparsePoint(current))
                {
                    reason = "桌面目录是云同步重解析点";
                    return true;
                }
            }

            current = Path.GetDirectoryName(current);
        }

        reason = string.Empty;
        return false;
    }

    private static bool IsCloudReparsePoint(string path)
    {
        nint handle = FindFirstFile(path, out var data);
        if (handle == 0 || handle == -1) return false;
        try
        {
            uint tag = data.Reserved0;
            return (tag & ~IoReparseTagCloudMask) == IoReparseTagCloudBase || tag == IoReparseTagOneDrive;
        }
        finally
        {
            FindClose(handle);
        }
    }

    private static string? ResolveVolumeIdentifier(string path)
    {
        string probe = ResolveExistingProbePath(path);
        char* mountBuffer = stackalloc char[1024];
        if (GetVolumePathName(probe, mountBuffer, 1024) == 0) return null;

        string mountPoint = new(mountBuffer);
        char* volumeBuffer = stackalloc char[128];
        if (GetVolumeNameForVolumeMountPoint(mountPoint, volumeBuffer, 128) != 0)
            return new string(volumeBuffer);

        return mountPoint;
    }

    private static string ResolveExistingProbePath(string path)
    {
        string current = Path.GetFullPath(path);
        while (!Directory.Exists(current) && !File.Exists(current))
        {
            string? parent = Path.GetDirectoryName(current);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, current, StringComparison.OrdinalIgnoreCase))
                break;
            current = parent;
        }

        return current;
    }

    private static string TrimTrailingSeparators(string path)
    {
        string? root = Path.GetPathRoot(path);
        if (!string.IsNullOrEmpty(root) && string.Equals(path, root, StringComparison.OrdinalIgnoreCase))
            return path;
        return path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
