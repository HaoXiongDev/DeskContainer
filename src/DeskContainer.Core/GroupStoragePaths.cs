namespace DeskContainer.Core;

public static class GroupStoragePaths
{
    private const string StagingPrefix = ".deskcontainer.";
    private const string FileStagingSuffix = ".part";
    private const string DirectoryStagingSuffix = ".staging";

    private static readonly HashSet<string> ReservedDeviceNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    public static string GetDefaultStorageRoot() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "DeskContainer");

    public static string GetGroupsRoot(string dataDirectory) =>
        Path.Combine(dataDirectory, "Groups");

    public static string GetGroupFolder(string dataDirectory, Guid groupId) =>
        Path.Combine(GetGroupsRoot(dataDirectory), groupId.ToString("D"));

    public static string SanitizeFolderName(string? title)
    {
        string raw = (title ?? string.Empty).Trim();
        char[] invalidChars = Path.GetInvalidFileNameChars();
        char[] chars = raw.ToCharArray();
        for (int index = 0; index < chars.Length; index++)
        {
            if (Array.IndexOf(invalidChars, chars[index]) >= 0)
                chars[index] = '_';
        }

        string sanitized = new string(chars).Trim().TrimEnd('.');
        if (string.IsNullOrWhiteSpace(sanitized) || ReservedDeviceNames.Contains(sanitized))
            return "分组";
        return sanitized;
    }

    public static (string Path, bool WasRenamed) AllocateGroupFolder(
        string storageRoot,
        string? title,
        Func<string, bool> isOccupied) =>
        AllocateAvailablePath(storageRoot, SanitizeFolderName(title), isOccupied, isDirectory: true);

    public static string BuildStagingPath(string targetDirectory, Guid operationId, bool isDirectory) =>
        Path.Combine(targetDirectory, $"{StagingPrefix}{operationId:N}{(isDirectory ? DirectoryStagingSuffix : FileStagingSuffix)}");

    public static bool IsStagingArtifact(string path)
    {
        string name = Path.GetFileName(path);
        return name.StartsWith(StagingPrefix, StringComparison.OrdinalIgnoreCase) &&
               (name.EndsWith(FileStagingSuffix, StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(DirectoryStagingSuffix, StringComparison.OrdinalIgnoreCase));
    }

    public static string NormalizePath(string path)
    {
        string full = Path.GetFullPath(path);
        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
            return full;
        return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    public static bool IsSupportedShortcutExtension(string path)
    {
        string extension = Path.GetExtension(path);
        return string.Equals(extension, ".lnk", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(extension, ".url", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsVirtualShellItem(string path) =>
        string.IsNullOrWhiteSpace(path) ||
        path.StartsWith("::", StringComparison.Ordinal) ||
        !Path.IsPathFullyQualified(path);

    public static bool IsSystemDesktopIcon(string path, string? userProfilePath = null)
    {
        if (IsVirtualShellItem(path)) return true;
        if (!string.IsNullOrWhiteSpace(userProfilePath) &&
            string.Equals(NormalizePath(path), NormalizePath(userProfilePath), StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    public static string[] FilterOutSystemDesktopIcons(
        IEnumerable<string> items,
        string? userProfilePath,
        out int blockedSystemCount)
    {
        var allowed = new List<string>();
        int blocked = 0;
        foreach (string item in items)
        {
            if (IsSystemDesktopIcon(item, userProfilePath))
                blocked++;
            else
                allowed.Add(item);
        }

        blockedSystemCount = blocked;
        return allowed.ToArray();
    }

    public static bool IsDirectChildOf(string filePath, string directoryPath)
    {
        if (IsVirtualShellItem(filePath) || string.IsNullOrWhiteSpace(directoryPath)) return false;
        string? parent = Path.GetDirectoryName(NormalizePath(filePath));
        if (string.IsNullOrEmpty(parent)) return false;
        return string.Equals(NormalizePath(parent), NormalizePath(directoryPath), StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsUnderDirectory(string path, string rootDirectory)
    {
        if (IsVirtualShellItem(path) || string.IsNullOrWhiteSpace(rootDirectory)) return false;
        string normalizedPath = NormalizePath(path);
        string normalizedRoot = NormalizePath(rootDirectory);
        if (string.Equals(normalizedPath, normalizedRoot, StringComparison.OrdinalIgnoreCase)) return true;
        string prefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Allocates a non-conflicting path in <paramref name="directory"/> without overwriting existing files.</summary>
    public static (string Path, bool WasRenamed) AllocateAvailablePath(
        string directory,
        string desiredFileName,
        Func<string, bool> isOccupied) =>
        AllocateAvailablePath(directory, desiredFileName, isOccupied, isDirectory: false);

    /// <summary>Allocates a non-conflicting file or directory path in <paramref name="directory"/>.</summary>
    public static (string Path, bool WasRenamed) AllocateAvailablePath(
        string directory,
        string desiredName,
        Func<string, bool> isOccupied,
        bool isDirectory)
    {
        string candidate = System.IO.Path.Combine(directory, desiredName);
        if (!isOccupied(candidate)) return (candidate, false);

        string baseName = isDirectory ? desiredName : System.IO.Path.GetFileNameWithoutExtension(desiredName);
        string extension = isDirectory ? string.Empty : System.IO.Path.GetExtension(desiredName);
        for (int suffix = 2; suffix <= 10_000; suffix++)
        {
            string numbered = System.IO.Path.Combine(directory, $"{baseName} ({suffix}){extension}");
            if (!isOccupied(numbered)) return (numbered, true);
        }

        throw new InvalidOperationException($"无法为“{desiredName}”分配可用名称。");
    }
}
