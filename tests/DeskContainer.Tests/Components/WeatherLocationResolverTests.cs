using DeskContainer.App;
using DeskContainer.Core.ExternalApis.Weather;
using Xunit;

namespace DeskContainer.Tests;

public sealed class WeatherLocationResolverTests
{
    [Fact]
    public async Task ReadsFreshSystemPositionBeforeEachForecast()
    {
        Queue<(double, double)?> positions = new();
        positions.Enqueue((30.123, 120.456));
        positions.Enqueue((31.234, 121.567));
        var resolver = new WeatherLocationResolver(
            _ => Task.FromResult(positions.Dequeue()),
            (_, _) => throw new InvalidOperationException(),
            (latitude, _, _) => Task.FromResult<string?>(latitude == 30.12 ? "First" : "Second"));

        (WeatherLocation? first, bool fallback) = await resolver.ResolveAsync("City", CancellationToken.None);
        Assert.False(fallback);
        Assert.NotNull(first);
        Assert.Equal("First", first.Name);
        Assert.Equal(30.12, first.Latitude);
        Assert.Equal(120.46, first.Longitude);
        (WeatherLocation? second, _) = await resolver.ResolveAsync("City", CancellationToken.None);
        Assert.NotNull(second);
        Assert.Equal("Second", second.Name);
        Assert.Equal(31.23, second.Latitude);
    }

    [Fact]
    public async Task ReturnsToSystemPositionAfterFallback()
    {
        bool available = false;
        var resolver = new WeatherLocationResolver(
            _ => Task.FromResult<(double, double)?>(available ? (10, 20) : null),
            (city, _) => Task.FromResult<WeatherLocation?>(new WeatherLocation(city, 30, 40)),
            (_, _, _) => Task.FromResult<string?>("Local"));

        (WeatherLocation? first, bool fallback) = await resolver.ResolveAsync("City", CancellationToken.None);
        Assert.True(fallback);
        Assert.Equal("City", first?.Name);
        available = true;
        (WeatherLocation? second, bool stillFallback) = await resolver.ResolveAsync("City", CancellationToken.None);
        Assert.False(stillFallback);
        Assert.Equal(10d, second?.Latitude);
    }

    [Fact]
    public async Task FailedLookupKeepsCoordinatesAndOnlySuccessfulNamesAreCached()
    {
        int calls = 0;
        var resolver = new WeatherLocationResolver(
            _ => Task.FromResult<(double, double)?>((11, 22)),
            (_, _) => throw new InvalidOperationException(),
            (_, _, _) => ++calls == 1 ? throw new OperationCanceledException() : Task.FromResult<string?>("Local"));

        (WeatherLocation? first, bool fallback) = await resolver.ResolveAsync("City", CancellationToken.None);
        Assert.False(fallback);
        Assert.Equal(11d, first?.Latitude);
        Assert.Equal(22d, first?.Longitude);
        (WeatherLocation? second, _) = await resolver.ResolveAsync("City", CancellationToken.None);
        Assert.Equal("Local", second?.Name);
        await resolver.ResolveAsync("City", CancellationToken.None);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task CancellationDoesNotTriggerCityRequest()
    {
        var resolver = new WeatherLocationResolver(
            _ => Task.FromResult<(double, double)?>(null),
            (_, _) => throw new InvalidOperationException(),
            (_, _, _) => throw new InvalidOperationException());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            resolver.ResolveAsync("City", new CancellationToken(true)));
    }
}
