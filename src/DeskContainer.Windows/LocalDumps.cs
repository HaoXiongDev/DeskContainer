using System.Security;
using Microsoft.Win32;

namespace DeskContainer.Windows;

public static class LocalDumps
{
    private const string KeyPath = @"SOFTWARE\Microsoft\Windows\Windows Error Reporting\LocalDumps";
    private const string Folder = @"%LOCALAPPDATA%\DeskContainer\crashes";
    private static readonly string[] Targets = ["DeskContainer.exe", "DeskContainer.Settings.exe"];

    internal static bool IsTarget(string image) => Targets.Contains(image, StringComparer.OrdinalIgnoreCase);

    public static bool? Enabled
    {
        get
        {
            try
            {
                using var root = Registry.LocalMachine.OpenSubKey(KeyPath);
                return root is null ? false : Read(root);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
            {
                return null;
            }
        }
    }

    // Only modify keys owned by this feature. Leave administrator policies intact.
    internal static bool? Read(RegistryKey root)
    {
        int count = 0;
        foreach (string image in Targets)
        {
            using var key = root.OpenSubKey(image);
            if (key is null) continue;
            if (key.SubKeyCount != 0 || key.ValueCount != 4 ||
                key.GetValue("DeskContainerManaged") is not 1 ||
                key.GetValue("DumpType") is not 1 || key.GetValue("DumpCount") is not 5 ||
                key.GetValue("DumpFolder", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string != Folder ||
                key.GetValueKind("DumpFolder") != RegistryValueKind.ExpandString)
                return null;
            count++;
        }
        return count == 0 ? false : count == Targets.Length ? true : null;
    }

    public static bool Configure(bool enabled)
    {
        try
        {
            using var root = Registry.LocalMachine.CreateSubKey(KeyPath);
            return Configure(root, enabled);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or SecurityException)
        {
            return false;
        }
    }

    internal static bool Configure(RegistryKey root, bool enabled)
    {
        if (Read(root) is not bool current) return false;
        if (current == enabled) return true;
        var changed = new Stack<string>();
        try
        {
            foreach (string image in Targets)
            {
                if (enabled)
                {
                    using var key = root.CreateSubKey(image);
                    changed.Push(image);
                    Write(key);
                }
                else
                {
                    root.DeleteSubKey(image);
                    changed.Push(image);
                }
            }
            return true;
        }
        catch
        {
            foreach (string image in changed)
            {
                if (enabled) root.DeleteSubKey(image, false);
                else
                {
                    using var key = root.CreateSubKey(image);
                    Write(key);
                }
            }
            throw;
        }
    }

    private static void Write(RegistryKey key)
    {
        key.SetValue("DeskContainerManaged", 1);
        key.SetValue("DumpFolder", Folder, RegistryValueKind.ExpandString);
        key.SetValue("DumpType", 1);
        key.SetValue("DumpCount", 5);
    }
}
