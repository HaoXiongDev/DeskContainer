using System.Security.Principal;
using Microsoft.Win32;

namespace DeskContainer.Windows;

public enum StartupRegistration { Missing, CurrentExecutable, OtherExecutable, LegacyRegistration, NeedsRepair }

public static class SignInStartup
{
    public const string LaunchArgument = "--startup";
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "DeskContainer";

    public static StartupRegistration Read(string executable)
    {
        executable = Path.GetFullPath(executable);
        var scheduler = ForCurrentUser();
        var task = scheduler.Read();
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        object? legacy = ReadValue(key);
        if (scheduler.IsForExecutable(task, executable))
        {
            if (IsLegacyCommand(legacy)) return StartupRegistration.LegacyRegistration;
            return scheduler.IsCurrent(task, executable) ? StartupRegistration.CurrentExecutable : StartupRegistration.NeedsRepair;
        }
        if (task is null && Matches(legacy, executable)) return StartupRegistration.LegacyRegistration;
        return task is null && legacy is null ? StartupRegistration.Missing : StartupRegistration.OtherExecutable;
    }

    public static Action? Apply(string executable, bool enabled)
    {
        executable = Path.GetFullPath(executable);
        if (enabled && !File.Exists(executable)) throw new InvalidDataException("找不到要注册的 DeskContainer.exe。");

        var scheduler = ForCurrentUser();
        var previous = scheduler.Read();
        bool changeTask = enabled ? !scheduler.IsCurrent(previous, executable) : scheduler.IsForExecutable(previous, executable);
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        object? legacy = ReadValue(key);
        bool removeLegacy = enabled ? IsLegacyCommand(legacy) : Matches(legacy, executable);
        if (!changeTask && !removeLegacy) return null;

        if (changeTask) scheduler.Write(enabled ? scheduler.CreateDefinition(executable) : null);
        Action? restoreLegacy;
        try { restoreLegacy = removeLegacy ? RemoveLegacy(legacy) : null; }
        catch (Exception error) when (changeTask)
        {
            try { RestoreTask(); }
            catch (Exception rollbackError)
            {
                throw new IOException($"无法迁移旧启动项或恢复原登录任务。{error.Message} {rollbackError.Message}",
                    new AggregateException(error, rollbackError));
            }
            throw;
        }

        return () =>
        {
            restoreLegacy?.Invoke();
            if (changeTask) RestoreTask();
        };

        void RestoreTask()
        {
            var current = scheduler.Read();
            if (enabled ? !scheduler.IsCurrent(current, executable) : current is not null)
                throw new IOException("Windows 登录任务已被其他操作更改。");
            scheduler.Write(previous);
        }
    }

    private static LogonScheduledTask ForCurrentUser()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new LogonScheduledTask(identity.User?.Value ?? throw new IOException("无法获取当前 Windows 用户的 SID。"), identity.Name);
    }

    private static bool Matches(object? value, string executable) => value is string command &&
        string.Equals(command, $"\"{executable}\" {LaunchArgument}", StringComparison.OrdinalIgnoreCase);

    private static bool IsLegacyCommand(object? value)
    {
        const string suffix = "\" " + LaunchArgument;
        if (value is not string command || command.Length <= suffix.Length + 1 ||
            command[0] != '"' || !command.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return false;
        string path = command[1..^suffix.Length];
        return Path.IsPathFullyQualified(path) && string.Equals(Path.GetFileName(path), "DeskContainer.exe", StringComparison.OrdinalIgnoreCase);
    }

    private static object? ReadValue(RegistryKey? key) =>
        key?.GetValue(ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);

    private static Action? RemoveLegacy(object? previous)
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        object? current = ReadValue(key);
        if (key is null || current is null) return null;
        if (!Equals(previous, current)) throw new IOException("旧的 Windows 启动项已被其他操作更改。");
        var kind = key.GetValueKind(ValueName);
        key.DeleteValue(ValueName, throwOnMissingValue: false);
        return () =>
        {
            using var restored = Registry.CurrentUser.CreateSubKey(RunKey);
            if (ReadValue(restored) is not null) throw new IOException("旧的 Windows 启动项已被其他操作更改。");
            restored.SetValue(ValueName, current, kind);
        };
    }
}
