using System.Net.Http;
using System.Text.Json;
using DeskContainer.Core.ExternalApis.Weather;

namespace DeskContainer.App;

internal sealed class WeatherLocationResolver(
    Func<CancellationToken, Task<(double Latitude, double Longitude)?>> locate,
    Func<string, CancellationToken, Task<WeatherLocation?>> findCity,
    Func<double, double, CancellationToken, Task<string?>> reverseGeocode)
{
    private WeatherLocation? _fallback;
    private WeatherLocation? _current;

    internal async Task<(WeatherLocation? Location, bool IsFallback)> ResolveAsync(string city, CancellationToken token)
    {
        (double Latitude, double Longitude)? position = await locate(token);
        token.ThrowIfCancellationRequested();
        if (position is { } point)
        {
            double latitude = Math.Round(point.Latitude, 2);
            double longitude = Math.Round(point.Longitude, 2);
            if (_current is not null
                && _current.Latitude == latitude
                && _current.Longitude == longitude)
            {
                return (_current, false);
            }

            _current = null;
            string? name = null;
            using CancellationTokenSource timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(TimeSpan.FromSeconds(8));
            try
            {
                name = await reverseGeocode(latitude, longitude, timeout.Token);
            }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException or OperationCanceledException)
            {
                // A failed lookup must not prevent a forecast for the device coordinates.
            }
            token.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(name))
            {
                return (new WeatherLocation("\u672c\u5730\u5929\u6c14", latitude, longitude), false);
            }

            _current = new WeatherLocation(name.Trim(), latitude, longitude);
            return (_current, false);
        }

        _fallback ??= await findCity(city, token);
        return (_fallback, true);
    }
}
