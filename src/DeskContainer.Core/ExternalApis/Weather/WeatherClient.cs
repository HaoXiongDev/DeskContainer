using System.Net.Http.Json;

namespace DeskContainer.Core.ExternalApis.Weather;

public sealed class WeatherClient(HttpClient http)
{
    public async Task<WeatherLocation?> FindCityAsync(string city, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(city);
        string url = "https://geocoding-api.open-meteo.com/v1/search?count=1&language=zh&name=" +
            Uri.EscapeDataString(city.Trim());
        var response = await http.GetFromJsonAsync(url, WeatherJsonContext.Default.LocationResponse, cancellationToken)
            .ConfigureAwait(false);
        return response?.Results?.FirstOrDefault();
    }

    // This endpoint accepts only the calling device's current position.
    public async Task<string?> GetCurrentCityAsync(double latitude, double longitude, CancellationToken cancellationToken)
    {
        string coordinates = FormattableString.Invariant($"latitude={latitude}&longitude={longitude}");
        string url = $"https://api.bigdatacloud.net/data/reverse-geocode-client?{coordinates}&localityLanguage=zh";
        CityResponse? response = await http.GetFromJsonAsync(url, WeatherJsonContext.Default.CityResponse, cancellationToken)
            .ConfigureAwait(false);
        return string.IsNullOrWhiteSpace(response?.City) ? response?.Locality : response.City;
    }

    public async Task<WeatherSnapshot> GetWeatherAsync(WeatherLocation location, CancellationToken cancellationToken)
    {
        string coordinates = FormattableString.Invariant($"latitude={location.Latitude}&longitude={location.Longitude}");
        string url = $"https://api.open-meteo.com/v1/forecast?{coordinates}" +
            "&current=temperature_2m,weather_code,is_day&daily=temperature_2m_max,temperature_2m_min&timezone=auto&forecast_days=1";
        var response = await http.GetFromJsonAsync(url, WeatherJsonContext.Default.ForecastResponse, cancellationToken)
            .ConfigureAwait(false);

        if (response?.Current is not
                { Time: var time, Temperature2m: double temperature, WeatherCode: int code, IsDay: int day }
            || time == default
            || response.Daily is not { Temperature2mMax: [double high, ..], Temperature2mMin: [double low, ..] })
        {
            throw new InvalidDataException("天气服务返回的数据不完整。");
        }

        return new(time, temperature, high, low, code, day == 1);
    }
}
