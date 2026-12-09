using System.Diagnostics;
using Serilog;
using Serilog.Core;
using Serilog.Debugging;
using Serilog.Events;

namespace DeskContainer.App;

internal static class AppLog
{
    private static readonly Lazy<Logger> Logger = new(() => CreateLogger(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer", "logs")));

    public static void DropFailed(Exception error) => Write("ERROR", "读取拖放文件失败。", error);

    public static void WindowProcedureFailed(Exception error) => Write("ERROR", "窗口消息处理失败。", error);

    public static void Write(string level, string message, Exception? exception = null)
    {
        LogEventLevel eventLevel = level switch
        {
            "ERROR" => LogEventLevel.Error,
            "WARN" => LogEventLevel.Warning,
            _ => LogEventLevel.Information,
        };
        Logger.Value.Write(eventLevel, exception, "{Message}", message);
    }

    internal static Logger CreateLogger(string directory)
    {
        SelfLog.Enable(message => Debug.WriteLine(message));
        try
        {
            Directory.CreateDirectory(directory);
            MigrateLegacyLogs(directory);
            return new LoggerConfiguration()
                .WriteTo.File(
                    Path.Combine(directory, "app-.log"),
                    rollingInterval: RollingInterval.Day,
                    fileSizeLimitBytes: 1024 * 1024,
                    rollOnFileSizeLimit: true,
                    retainedFileCountLimit: 14,
                    retainedFileTimeLimit: TimeSpan.FromDays(7),
                    outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
                .CreateLogger();
        }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
        {
            Debug.WriteLine($"DeskContainer log initialization failed. {failure.Message}");
            return new LoggerConfiguration().CreateLogger();
        }
    }

    private static void MigrateLegacyLogs(string directory)
    {
        foreach (string name in new[] { "app.log", "app.log.1" })
        {
            string source = Path.Combine(directory, name);
            if (!File.Exists(source)) continue;
            try
            {
                // Keep the last-write day so the file sink can apply its normal retention.
                string day = File.GetLastWriteTime(source).ToString("yyyyMMdd", System.Globalization.CultureInfo.InvariantCulture);
                int sequence = 1;
                string target;
                do
                {
                    target = Path.Combine(directory, $"app-{day}_{sequence:D3}.log");
                    sequence++;
                }
                while (File.Exists(target));
                File.Move(source, target);
            }
            catch (Exception failure) when (failure is IOException or UnauthorizedAccessException)
            {
                Debug.WriteLine($"DeskContainer legacy log migration failed. {failure.Message}");
            }
        }
    }

    public static void CloseAndFlush()
    {
        if (Logger.IsValueCreated) Logger.Value.Dispose();
    }
}
