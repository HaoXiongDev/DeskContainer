namespace DeskContainer.Guardian;

internal static class GuardianProtocol
{
    internal const string LockName = @"Local\DeskContainer.DesktopTakeoverWatch";
    internal static readonly TimeSpan GuardianTimeout = TimeSpan.FromSeconds(6);

    internal static string EventPrefix(Guid token) => @"Local\DeskContainer.DesktopTakeover." + token.ToString("N");

    internal static string RecordPath(int sessionId, bool full = true) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer",
        full ? $"desktop-full-{sessionId}.json" : $"desktop-takeover-{sessionId}.json");

    internal static bool Enter(Mutex gate)
    {
        try { return gate.WaitOne(GuardianTimeout); }
        catch (AbandonedMutexException) { return true; }
    }
}
