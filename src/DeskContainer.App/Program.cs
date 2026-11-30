namespace DeskContainer.App;

internal static class Program
{
    [STAThread]
    private static int Main()
    {
        using var instance = new Mutex(true, @"Local\DeskContainer.App", out bool first);
        if (!first) return 0;
        try
        {
            using var application = new ApplicationHost();
            application.Run();
            return 0;
        }
        catch (Exception exception)
        {
            AppLog.Write("ERROR", "应用启动或运行失败。", exception);
            DeskContainer.Windows.Win32.MessageBox(0, exception.Message, "DeskContainer", 0x10);
            return 1;
        }
        finally
        {
            AppLog.CloseAndFlush();
        }
    }
}
