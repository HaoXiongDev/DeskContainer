using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace DeskContainer.Windows;

internal sealed class LogonScheduledTask(string userSid, string userName)
{
    private const int TaskNotFound = 2;
    private static readonly XNamespace TaskXml = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    // Use the Windows Task Scheduler COM automation interface in Windows PowerShell.
    // The UTF-8 streams preserve task definitions containing non-ASCII paths.
    private const string SchedulerScript = """
        $ErrorActionPreference = 'Stop'
        [Console]::InputEncoding = [Text.UTF8Encoding]::new($false)
        [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
        try {
            $scheduler = New-Object -ComObject 'Schedule.Service'
            $scheduler.Connect()
            $root = $scheduler.GetFolder('\')
            $name = $env:DESKCONTAINER_LOGON_TASK
            switch ($env:DESKCONTAINER_LOGON_OPERATION) {
                'read' { [Console]::Out.Write($root.GetTask($name).Xml) }
                'register' {
                    $xml = [Console]::In.ReadToEnd()
                    # TASK_CREATE_OR_UPDATE | TASK_IGNORE_REGISTRATION_TRIGGERS, TASK_LOGON_INTERACTIVE_TOKEN
                    $null = $root.RegisterTask($name, $xml, 0x26, $null, $null, 3, $null)
                }
                'delete' { $root.DeleteTask($name, 0) }
            }
        } catch {
            $failure = $_.Exception.GetBaseException()
            if ($failure.HResult -eq -2147024894) { exit 2 }
            [Console]::Error.WriteLine($failure.Message)
            exit 1
        }
        """;

    public XElement? Read()
    {
        string? xml = Execute("read");
        if (xml is null) return null;
        try { return XElement.Parse(xml); }
        catch (XmlException error) { throw new IOException("无法读取登录任务定义。", error); }
    }

    public void Write(XElement? definition)
    {
        if (definition is null) Execute("delete");
        else Execute("register", definition.ToString());
    }

    public bool IsForExecutable(XElement? task, string executable) =>
        string.Equals((string?)task?.Element(TaskXml + "Actions")?.Element(TaskXml + "Exec")?.Element(TaskXml + "Command"),
            executable, StringComparison.OrdinalIgnoreCase);

    public bool IsCurrent(XElement? task, string executable)
    {
        if (task is null || !IsForExecutable(task, executable)) return false;
        var triggers = task.Element(TaskXml + "Triggers");
        var trigger = triggers?.Element(TaskXml + "LogonTrigger");
        var principal = task.Element(TaskXml + "Principals")?.Element(TaskXml + "Principal");
        var settings = task.Element(TaskXml + "Settings");
        var actions = task.Element(TaskXml + "Actions");
        var action = actions?.Element(TaskXml + "Exec");
        return triggers?.Elements().Count() == 1 &&
            IsCurrentUser((string?)trigger?.Element(TaskXml + "UserId")) &&
            (bool?)trigger?.Element(TaskXml + "Enabled") is not false &&
            (string?)trigger?.Element(TaskXml + "Delay") is null or "PT0S" &&
            IsCurrentUser((string?)principal?.Element(TaskXml + "UserId")) &&
            (string?)principal?.Element(TaskXml + "LogonType") == "InteractiveToken" &&
            (string?)principal?.Element(TaskXml + "RunLevel") is null or "LeastPrivilege" &&
            (bool?)settings?.Element(TaskXml + "Enabled") is not false &&
            (bool?)settings?.Element(TaskXml + "DisallowStartIfOnBatteries") is false &&
            (bool?)settings?.Element(TaskXml + "StopIfGoingOnBatteries") is false &&
            (string?)settings?.Element(TaskXml + "ExecutionTimeLimit") == "PT0S" &&
            actions?.Elements().Count() == 1 &&
            (string?)action?.Element(TaskXml + "Arguments") == SignInStartup.LaunchArgument &&
            string.Equals((string?)action?.Element(TaskXml + "WorkingDirectory"),
                Path.GetDirectoryName(executable), StringComparison.OrdinalIgnoreCase);
    }

    // Task Scheduler can export the same identity as a SID or as a qualified account name.
    private bool IsCurrentUser(string? account) => string.Equals(account, userSid, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(account, userName, StringComparison.OrdinalIgnoreCase);

    public XElement CreateDefinition(string executable) => new(TaskXml + "Task", new XAttribute("version", "1.2"),
        new XElement(TaskXml + "Triggers",
            new XElement(TaskXml + "LogonTrigger", new XElement(TaskXml + "UserId", userSid))),
        new XElement(TaskXml + "Principals",
            new XElement(TaskXml + "Principal", new XAttribute("id", "CurrentUser"),
                new XElement(TaskXml + "UserId", userSid),
                new XElement(TaskXml + "LogonType", "InteractiveToken"),
                new XElement(TaskXml + "RunLevel", "LeastPrivilege"))),
        new XElement(TaskXml + "Settings",
            new XElement(TaskXml + "MultipleInstancesPolicy", "IgnoreNew"),
            new XElement(TaskXml + "DisallowStartIfOnBatteries", false),
            new XElement(TaskXml + "StopIfGoingOnBatteries", false),
            new XElement(TaskXml + "ExecutionTimeLimit", "PT0S")),
        new XElement(TaskXml + "Actions", new XAttribute("Context", "CurrentUser"),
            new XElement(TaskXml + "Exec", new XElement(TaskXml + "Command", executable),
                new XElement(TaskXml + "Arguments", SignInStartup.LaunchArgument),
                new XElement(TaskXml + "WorkingDirectory", Path.GetDirectoryName(executable)))));

    private string? Execute(string operation, string? definition = null)
    {
        var startInfo = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = Utf8,
            StandardOutputEncoding = Utf8,
            StandardErrorEncoding = Utf8,
        };
        startInfo.ArgumentList.Add("-NoLogo");
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-EncodedCommand");
        startInfo.ArgumentList.Add(Convert.ToBase64String(Encoding.Unicode.GetBytes(SchedulerScript)));
        startInfo.Environment["DESKCONTAINER_LOGON_TASK"] = $"DeskContainer - {userSid}";
        startInfo.Environment["DESKCONTAINER_LOGON_OPERATION"] = operation;

        try
        {
            using var process = Process.Start(startInfo) ?? throw new IOException("无法启动 Windows PowerShell。");
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            if (definition is not null) process.StandardInput.Write(definition);
            process.StandardInput.Close();
            process.WaitForExit();
            if (process.ExitCode == 0) return output.GetAwaiter().GetResult();
            if (process.ExitCode == TaskNotFound && (operation is "read" or "delete")) return null;
            throw new IOException($"无法操作 Windows 登录任务。{error.GetAwaiter().GetResult().Trim()}");
        }
        catch (Win32Exception error) { throw new IOException("无法启动 Windows 登录任务管理工具。", error); }
    }
}
