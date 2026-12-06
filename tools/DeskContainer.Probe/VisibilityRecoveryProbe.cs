using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using DeskContainer.Windows;

namespace DeskContainer.Probe;

internal static class VisibilityRecoveryProbe
{
    private const string VerifySwitch = "--verify-visibility-recovery";
    private const string OwnerSwitch = "--visibility-fixture-owner";
    private const string WatchSwitch = "--visibility-fixture-watch";
    private const string Hidden = "hidden";
    private const string Restored = "restored";

    public static bool TryRun(string[] args, out int exitCode)
    {
        exitCode = 0;
        switch (args)
        {
            case [VerifySwitch]:
                Verify(originallyVisible: true, ExitScenario.Normal);
                Verify(originallyVisible: true, ExitScenario.OwnerKilled);
                Verify(originallyVisible: false, ExitScenario.OwnerKilled);
                Verify(originallyVisible: true, ExitScenario.BothKilled);
                VerifyReplacement();
                return true;
            case [OwnerSwitch]:
                Console.ReadLine();
                return true;
            case [WatchSwitch, var window, var fixture, var owner, var started, var recordPath]:
                exitCode = Watch(nint.Parse(window, CultureInfo.InvariantCulture), int.Parse(fixture, CultureInfo.InvariantCulture),
                    int.Parse(owner, CultureInfo.InvariantCulture), long.Parse(started, CultureInfo.InvariantCulture), recordPath);
                return true;
            default:
                return false;
        }
    }

    private enum ExitScenario { Normal, OwnerKilled, BothKilled }

    private static void Verify(bool originallyVisible, ExitScenario scenario)
    {
        nint window = CreateFixtureWindow();
        string recordPath = NewRecordPath();
        try
        {
            if (originallyVisible) Win32.ShowWindow(window, 4);
            if ((Win32.IsWindowVisible(window) != 0) != originallyVisible)
                throw new InvalidOperationException("The fixture did not start with the expected visibility.");

            using var owner = Start(OwnerSwitch);
            try
            {
                using var watcher = Start(WatchSwitch, window.ToString(CultureInfo.InvariantCulture),
                    Environment.ProcessId.ToString(CultureInfo.InvariantCulture), owner.Id.ToString(CultureInfo.InvariantCulture),
                    owner.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture), recordPath);
                try
                {
                    Expect(watcher, Hidden);
                    if (Win32.IsWindowVisible(window) != 0 || File.Exists(recordPath) != originallyVisible)
                        throw new InvalidOperationException("The fixture or recovery record did not reflect the hide operation.");

                    if (scenario == ExitScenario.BothKilled)
                    {
                        StopFixtureProcess(watcher);
                        StopFixtureProcess(owner);
                        if (!File.Exists(recordPath) || !new WindowVisibilityRecovery(recordPath).Restore(window))
                            throw new InvalidOperationException("Startup recovery could not replay the surviving record.");
                    }
                    else
                    {
                        if (scenario == ExitScenario.OwnerKilled) owner.Kill(entireProcessTree: false);
                        else watcher.StandardInput.WriteLine("restore");
                        Expect(watcher, Restored);
                        WaitUntil(() => watcher.HasExited);
                        if (watcher.ExitCode != 0) throw new InvalidOperationException("The watcher failed after restoring the fixture.");
                    }

                    if ((Win32.IsWindowVisible(window) != 0) != originallyVisible || File.Exists(recordPath))
                        throw new InvalidOperationException("The fixture did not return to its original state.");
                    if (scenario == ExitScenario.Normal)
                    {
                        if (owner.HasExited) throw new InvalidOperationException("The fixture owner exited before normal restoration.");
                        owner.StandardInput.WriteLine("exit");
                    }
                    WaitUntil(() => owner.HasExited);
                }
                finally { StopFixtureProcess(watcher); }
            }
            finally { StopFixtureProcess(owner); }
        }
        finally
        {
            Win32.DestroyWindow(window);
            File.Delete(recordPath);
        }

        Console.WriteLine($"PASS: {scenario}; initially visible: {originallyVisible}.");
    }

    private static void VerifyReplacement()
    {
        nint original = CreateFixtureWindow();
        nint replacement = 0;
        string recordPath = NewRecordPath();
        try
        {
            Win32.ShowWindow(original, 4);
            var recovery = new WindowVisibilityRecovery(recordPath);
            if (WindowVisibilityState.Read(original) is not { Visible: true } originalState || !recovery.Hide(originalState))
                throw new InvalidOperationException("The original fixture could not be hidden.");
            if (recovery.Restore(0) || !File.Exists(recordPath))
                throw new InvalidOperationException("An unavailable view must keep the recovery record pending.");

            replacement = CreateFixtureWindow();
            if (!recovery.Restore(replacement) || Win32.IsWindowVisible(replacement) != 0 || File.Exists(recordPath))
                throw new InvalidOperationException("A replacement view must keep its own visibility.");
        }
        finally
        {
            if (replacement != 0) Win32.DestroyWindow(replacement);
            Win32.DestroyWindow(original);
            File.Delete(recordPath);
        }

        Console.WriteLine("PASS: pending record while the view is unavailable; replacement visibility preserved.");
    }

    private static nint CreateFixtureWindow()
    {
        // A zero-sized tool window owned by this probe. Explorer and other apps remain untouched.
        nint window = Win32.CreateWindowEx(0x08000080, "STATIC", "DeskContainer visibility recovery fixture",
            0x80000000, 0, 0, 0, 0, 0, 0, Win32.GetModuleHandle(null), 0);
        if (window == 0) throw new Win32Exception(Marshal.GetLastPInvokeError());
        return window;
    }

    private static string NewRecordPath() =>
        Path.Combine(Path.GetTempPath(), "DeskContainer-fixture-" + Guid.NewGuid().ToString("N") + ".json");

    private static int Watch(nint window, int fixtureProcessId, int ownerProcessId, long ownerStartTicks, string recordPath)
    {
        if (WindowVisibilityState.Read(window) is not { } initial || initial.ProcessId != fixtureProcessId)
            return 2;

        using var owner = Process.GetProcessById(ownerProcessId);
        if (owner.StartTime.ToUniversalTime().Ticks != ownerStartTicks || owner.SessionId != initial.SessionId || owner.HasExited)
            return 2;

        Task ownerExit = owner.WaitForExitAsync();
        Task restoreRequest = Task.Run(Console.ReadLine);
        var recovery = new WindowVisibilityRecovery(recordPath);
        bool hidden = false;
        bool restored;
        try
        {
            if (!ownerExit.IsCompleted && recovery.Hide(initial))
            {
                hidden = true;
                Console.WriteLine(Hidden);
                Task.WhenAny(ownerExit, restoreRequest).GetAwaiter().GetResult();
            }
        }
        finally { restored = recovery.Restore(window); }

        if (!hidden || !restored) return 1;
        Console.WriteLine(Restored);
        return 0;
    }

    private static Process Start(params string[] arguments)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(info.FileName), "dotnet", StringComparison.OrdinalIgnoreCase))
            info.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        return Process.Start(info) ?? throw new InvalidOperationException("Could not start the visibility fixture process.");
    }

    private static void StopFixtureProcess(Process process)
    {
        if (process.HasExited) return;
        process.Kill(entireProcessTree: false);
        WaitUntil(() => process.HasExited);
    }

    private static void Expect(Process watcher, string expected)
    {
        Task<string?> response = watcher.StandardOutput.ReadLineAsync();
        WaitUntil(() => response.IsCompleted);
        if (response.GetAwaiter().GetResult() != expected)
            throw new InvalidOperationException($"The recovery fixture did not report '{expected}'.");
    }

    private static void WaitUntil(Func<bool> done)
    {
        var elapsed = Stopwatch.StartNew();
        while (!done())
        {
            if (elapsed.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Visibility recovery fixture timed out.");
            while (Win32.PeekMessage(out var message, 0, 0, 0, 1) != 0)
            {
                Win32.TranslateMessage(in message);
                Win32.DispatchMessage(in message);
            }
            Thread.Sleep(10);
        }
    }
}
