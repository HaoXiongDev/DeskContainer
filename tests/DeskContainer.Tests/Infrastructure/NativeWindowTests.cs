using DeskContainer.Windows;
using Xunit;

namespace DeskContainer.Tests;

public sealed class NativeWindowTests
{
    [Fact]
    public async Task ConcurrentWindowLifetimesRouteMessagesToTheirOwnHandlers()
    {
        const int workers = 4;
        const uint probe = 0x8001; // WM_APP + 1
        using var start = new Barrier(workers);
        await Task.WhenAll(Enumerable.Range(1, workers).Select(worker =>
            Task.Factory.StartNew(() =>
            {
                Assert.True(start.SignalAndWait(TimeSpan.FromSeconds(10)));
                for (int i = 0; i < 32; i++)
                {
                    nint token = worker * 100 + i;
                    using var window = new NativeWindow("", 0x80000000, 0, new(0, 0, 80, 60), 0,
                        (message, _, _) => message == probe ? token : null, _ => { });
                    Assert.Equal(token, Win32.SendMessage(window.Handle, probe, 0, 0));
                }
            }, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default)));
    }
}
