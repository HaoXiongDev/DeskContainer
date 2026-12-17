using System.Globalization;

namespace DeskContainer.Windows;

public static class CrashDiagnostics
{
    private static readonly string Root = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer");

    public static string Folder => Path.Combine(Root, "crashes");

    public static void Initialize()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Record("UnhandledException", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) =>
            Record("UnobservedTaskException", args.Exception);
        StampDumps();
    }

    public static void Record(string source, Exception? exception)
    {
        try
        {
            string directory = Path.Combine(Root, "logs");
            Directory.CreateDirectory(directory);
            DateTime now = DateTime.Now;
            string name = Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "DeskContainer");
            string path = Path.Combine(directory, FormattableString.Invariant($"{name}-errors-{now:yyyyMMdd}.log"));
            File.AppendAllText(path, $"{now:yyyy-MM-dd HH:mm:ss.fff zzz} [{Environment.ProcessId}] {source} {exception}{Environment.NewLine}");
        }
        catch (Exception)
        {
            // Diagnostics must never replace the original exception.
        }
    }

    public static void StampDumps() => StampDumps(Folder);

    internal static void StampDumps(string directory)
    {
        try
        {
            if (!Directory.Exists(directory)) return;
            var stamped = new List<FileInfo>();
            foreach (string path in Directory.GetFiles(directory, "DeskContainer*.dmp"))
            {
                string stem = Path.GetFileNameWithoutExtension(path);
                int suffix = stem.IndexOf('_');
                string original = suffix < 0 ? stem : stem[..suffix];
                int separator = original.LastIndexOf('.');
                if (separator < 0 || !LocalDumps.IsTarget(stem[..separator]) ||
                    !uint.TryParse(original.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _))
                    continue;

                if (suffix >= 0)
                {
                    string[] parts = stem[(suffix + 1)..].Split('_');
                    if ((parts.Length == 2 || (parts.Length == 3 && Guid.TryParseExact(parts[2], "N", out _))) &&
                        DateTime.TryParseExact($"{parts[0]}_{parts[1]}", "yyyy-MM-dd_HH-mm-ss",
                            CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                        stamped.Add(new FileInfo(path));
                    continue;
                }

                try
                {
                    // WER writes <image>.exe.<pid>.dmp. Skip files still being written.
                    using var file = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Delete);
                    if (file.Length == 0) continue;
                    string time = File.GetCreationTime(path).ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture);
                    string target = Path.Combine(directory, $"{stem}_{time}.dmp");
                    if (File.Exists(target)) target = Path.Combine(directory, $"{stem}_{time}_{Guid.NewGuid():N}.dmp");
                    File.Move(path, target);
                    stamped.Add(new FileInfo(target));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    // Retry on the next process start or exit.
                }
            }

            // WER may no longer count dumps after renaming.
            foreach (var old in stamped.OrderByDescending(file => file.CreationTimeUtc).Skip(5))
                old.Delete();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Record("StampDumps", error);
        }
    }
}
