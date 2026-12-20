using System.Net;
using System.Net.Http;
using DeskContainer.Core.ExternalApis.Weather;
using Xunit;

namespace DeskContainer.Tests;

public sealed class WeatherClientTests
{
    [Fact]
    public async Task QueriesEncodedCityThenReadsLocalForecast()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.Host == "geocoding-api.open-meteo.com")
            {
                Assert.Contains("name=A%26B", uri.Query);
                return """{"results":[{"name":"A&B","latitude":12.3,"longitude":-4.5}]}""";
            }
            Assert.Equal("api.open-meteo.com", uri.Host);
            Assert.Contains("latitude=12.3&longitude=-4.5", uri.Query);
            Assert.Contains("timezone=auto", uri.Query);
            return """
                {"current":{"time":"2026-12-18T06:45","temperature_2m":-2.4,"weather_code":71,"is_day":0},
                 "daily":{"temperature_2m_max":[1.2],"temperature_2m_min":[-5]}}
                """;
        }));
        var client = new WeatherClient(http);
        var city = await client.FindCityAsync("A&B", CancellationToken.None);
        Assert.NotNull(city);
        var weather = await client.GetWeatherAsync(city, CancellationToken.None);
        Assert.Equal(new WeatherSnapshot(new DateTime(2026, 12, 18, 6, 45, 0), -2.4, 1.2, -5, 71, false), weather);
        Assert.Equal("降雪", weather.Condition);
    }

    [Fact]
    public async Task ReverseGeocodingPrefersTheCityOverItsDistrict()
    {
        using var http = new HttpClient(new Handler(request =>
        {
            Uri uri = request.RequestUri!;
            Assert.Equal("api.bigdatacloud.net", uri.Host);
            Assert.Contains("latitude=12.34&longitude=56.78&localityLanguage=zh", uri.Query);
            return """{"city":"City","locality":"District"}""";
        }));
        var client = new WeatherClient(http);
        Assert.Equal("City", await client.GetCurrentCityAsync(12.34, 56.78, CancellationToken.None));
    }

    [Fact]
    public async Task NoMatchAndIncompleteWeatherDoNotProduceFakeValues()
    {
        using var http = new HttpClient(new Handler(_ => "{}"));
        var client = new WeatherClient(http);
        Assert.Null(await client.FindCityAsync("unknown", CancellationToken.None));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.GetWeatherAsync(new("test", 1, 2), CancellationToken.None));
    }

    [Fact]
    public async Task CancelledQueryStopsWithoutAResult()
    {
        using var http = new HttpClient(new Handler(_ => "{}"));
        var client = new WeatherClient(http);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.FindCityAsync("上海", new CancellationToken(true)));
    }

    private sealed class Handler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request)) });
        }
    }
}
