using System.Runtime.InteropServices;
using System.Text;
using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.Tests;

internal sealed class TestWorkspace : IDisposable
{
    public string Root { get; }
    public string DataDirectory { get; }
    public string StorageRoot { get; }
    public string FakeRecycleBin { get; }
    public string UserDesktop { get; }
    public string PublicDesktop { get; }
    public LayoutStore LayoutStore { get; }
    public MoveJournalStore JournalStore { get; }
    public TestShortcutMoveEnvironment Environment { get; }

    public TestWorkspace()
    {
        Root = Path.Combine(Path.GetTempPath(), "DeskContainer.Tests", Guid.NewGuid().ToString("N"));
        DataDirectory = Path.Combine(Root, "AppData");
        StorageRoot = Path.Combine(Root, "UserStorage");
        FakeRecycleBin = Path.Combine(Root, "FakeRecycleBin");
        UserDesktop = Path.Combine(Root, "UserDesktop");
        PublicDesktop = Path.Combine(Root, "PublicDesktop");
        Directory.CreateDirectory(DataDirectory);
        Directory.CreateDirectory(StorageRoot);
        Directory.CreateDirectory(FakeRecycleBin);
        Directory.CreateDirectory(UserDesktop);
        Directory.CreateDirectory(PublicDesktop);

        LayoutStore = new LayoutStore(DataDirectory);
        JournalStore = new MoveJournalStore(DataDirectory);
        Environment = new TestShortcutMoveEnvironment(UserDesktop, PublicDesktop, FakeRecycleBin);
    }

    public GroupShortcutMover CreateMover(Action<MoveStepHookPoint, MoveJournalEntry>? hook = null) =>
        new(LayoutStore, JournalStore, Environment, hook, StorageRoot);

    public string CreateLnk(string directory, string fileName, string? targetPath = null, string? arguments = null)
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        string resolvedTarget = targetPath ?? Path.Combine(System.Environment.SystemDirectory, "notepad.exe");

        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(resolvedTarget);
            if (!string.IsNullOrEmpty(arguments)) link.SetArguments(arguments);
            ((IPersistFile)link).Save(path, true);
        }
        finally
        {
            Marshal.FinalReleaseComObject(link);
        }

        return path;
    }

    public string CreateUrl(string directory, string fileName, string url = "https://example.com/")
    {
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, fileName);
        File.WriteAllText(path, $"[InternetShortcut]\r\nURL={url}\r\n", Encoding.UTF8);
        return path;
    }

    public string CreateSampleFolder(string directory, string folderName, string tag = "default")
    {
        string folder = Path.Combine(directory, folderName);
        Directory.CreateDirectory(folder);
        Directory.CreateDirectory(Path.Combine(folder, "EmptySub"));
        Directory.CreateDirectory(Path.Combine(folder, "Nested"));
        File.WriteAllText(Path.Combine(folder, "readme.txt"), $"root-{tag}", Encoding.UTF8);
        File.WriteAllText(Path.Combine(folder, "Nested", "data.json"), $"{{\"tag\":\"{tag}\"}}", Encoding.UTF8);
        return folder;
    }

    public static DesktopLayout CreateLayoutWithGroup(out DesktopGroup group, bool moveShortcutsOnDrop = true, string title = "测试分组")
    {
        group = new DesktopGroup
        {
            Id = Guid.NewGuid(),
            Title = title,
            MonitorId = "DISPLAY1",
            X = 40,
            Y = 40,
            Width = 420,
            Height = 340,
            MoveShortcutsOnDrop = moveShortcutsOnDrop,
        };
        return new DesktopLayout { Groups = [group] };
    }

    public void Dispose()
    {
        if (!Directory.Exists(Root)) return;
        try { Directory.Delete(Root, recursive: true); }
        catch { }
    }

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink;

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("000214F9-0000-0000-C000-000000000046")]
    private interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszFile, int cch, IntPtr pfd, uint fFlags);
        void GetIDList(out IntPtr ppidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszName, int cch);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string pszName);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszDir, int cch);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string pszDir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszArgs, int cch);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string pszArgs);
        void GetHotkey(out ushort pwHotkey);
        void SetHotkey(ushort wHotkey);
        void GetShowCmd(out int piShowCmd);
        void SetShowCmd(int iShowCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder pszIconPath, int cch, out int piIcon);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string pszIconPath, int iIcon);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string pszPathRel, uint dwReserved);
        void Resolve(IntPtr hwnd, uint fFlags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string pszFile);
    }

    [ComImport, InterfaceType(ComInterfaceType.InterfaceIsIUnknown), Guid("0000010b-0000-0000-C000-000000000046")]
    private interface IPersistFile
    {
        void GetClassID(out Guid pClassID);
        [PreserveSig] int IsDirty();
        void Load([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, uint dwMode);
        void Save([MarshalAs(UnmanagedType.LPWStr)] string pszFileName, [MarshalAs(UnmanagedType.Bool)] bool fRemember);
        void SaveCompleted([MarshalAs(UnmanagedType.LPWStr)] string pszFileName);
        void GetCurFile([MarshalAs(UnmanagedType.LPWStr)] out string ppszFileName);
    }
}

internal sealed class TestShortcutMoveEnvironment(string userDesktop, string? publicDesktop, string fakeRecycleBin) : IShortcutMoveEnvironment
{
    public string UserDesktop { get; set; } = userDesktop;
    public string UserProfile { get; set; } = Path.Combine(Path.GetDirectoryName(userDesktop)!, "UserProfile");
    public string? PublicDesktop { get; set; } = publicDesktop;
    public string FakeRecycleBin { get; } = fakeRecycleBin;
    public string? SyncedReason { get; set; }
    public bool SameVolume { get; set; } = true;
    public HashSet<string> ReparsePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, int> FailCopySourceErrors { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> FailRecyclePaths { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<(string Source, string RecycledCopy)> RecycledItems { get; } = [];
    public List<(string Source, string Target, bool IsDirectory)> ShellNotifications { get; } = [];
    public List<(string Path, bool IsDirectory)> ShellCreatedNotifications { get; } = [];

    public string GetUserDesktopPath() => UserDesktop;
    public string GetUserProfilePath() => UserProfile;
    public string? TryGetPublicDesktopPath() => PublicDesktop;

    public bool IsSyncedOrNetworkDesktop(string desktopPath, out string reason)
    {
        if (!string.IsNullOrEmpty(SyncedReason))
        {
            reason = SyncedReason;
            return true;
        }
        return DesktopStorage.IsSyncedOrNetworkPath(desktopPath, out reason);
    }

    public bool IsReparsePointOrCloudFile(string filePath) =>
        ReparsePaths.Contains(filePath) || DesktopStorage.IsReparsePointOrCloudFile(filePath);

    public bool ContainsReparsePointOrCloudEntry(string directoryPath)
    {
        if (IsReparsePointOrCloudFile(directoryPath)) return true;
        if (!Directory.Exists(directoryPath)) return false;

        foreach (string entry in Directory.EnumerateFileSystemEntries(directoryPath, "*", SearchOption.AllDirectories))
        {
            if (IsReparsePointOrCloudFile(entry)) return true;
        }

        return DesktopStorage.ContainsReparsePointOrCloudEntry(directoryPath);
    }

    public bool AreOnSameVolume(string pathA, string pathB) =>
        SameVolume && DesktopStorage.AreOnSameVolume(pathA, pathB);

    public FileIdentity CaptureIdentity(string path) =>
        WindowsShortcutMoveEnvironment.CaptureDiskIdentity(path);

    public bool TryCopyFileNoOverwrite(string sourcePath, string targetPath, out int win32Error)
    {
        if (FailCopySourceErrors.TryGetValue(sourcePath, out int simulatedError))
        {
            win32Error = simulatedError;
            return false;
        }
        foreach (var pair in FailCopySourceErrors)
        {
            if (GroupStoragePaths.IsUnderDirectory(sourcePath, pair.Key))
            {
                win32Error = pair.Value;
                return false;
            }
        }
        return DesktopStorage.TryCopyFileNoOverwrite(sourcePath, targetPath, out win32Error);
    }

    public bool TryMoveFileSameVolume(string sourcePath, string targetPath, out int win32Error) =>
        DesktopStorage.TryMoveFileSameVolume(sourcePath, targetPath, out win32Error);

    public bool TryRecyclePath(string path, out string? error)
    {
        if (FailRecyclePaths.TryGetValue(path, out string? simulatedError))
        {
            error = simulatedError;
            return false;
        }

        string destination = Path.Combine(FakeRecycleBin, $"{Guid.NewGuid():N}_{Path.GetFileName(path)}");
        if (Directory.Exists(path))
        {
            Directory.Move(path, destination);
        }
        else if (File.Exists(path))
        {
            File.Move(path, destination);
        }
        else
        {
            error = $"找不到待回收项：{path}";
            return false;
        }

        RecycledItems.Add((path, destination));
        error = null;
        return true;
    }

    public void NotifyShellMoved(string sourcePath, string targetPath) =>
        NotifyShellChanged(sourcePath, targetPath, isDirectory: false);

    public void NotifyShellChanged(string sourcePath, string targetPath, bool isDirectory) =>
        ShellNotifications.Add((sourcePath, targetPath, isDirectory));

    public void NotifyShellEntryCreated(string path, bool isDirectory) =>
        ShellCreatedNotifications.Add((path, isDirectory));
}

internal sealed class SimulatedCrashException(string message) : Exception(message);
