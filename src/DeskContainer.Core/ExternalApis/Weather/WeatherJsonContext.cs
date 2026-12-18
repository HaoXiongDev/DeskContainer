using System.Text.Json.Serialization;

namespace DeskContainer.Core.ExternalApis.Weather;

internal sealed record CityResponse(string? City, string? Locality);
internal sealed record LocationResponse(WeatherLocation[]? Results);
internal sealed record ForecastResponse(CurrentWeather? Current, DailyWeather? Daily);
internal sealed record CurrentWeather(DateTime Time, [property: JsonPropertyName("temperature_2m")] double? Temperature2m, int? WeatherCode, int? IsDay);
internal sealed record DailyWeather([property: JsonPropertyName("temperature_2m_max")] double?[]? Temperature2mMax,
    [property: JsonPropertyName("temperature_2m_min")] double?[]? Temperature2mMin);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(CityResponse))]
[JsonSerializable(typeof(LocationResponse))]
[JsonSerializable(typeof(ForecastResponse))]
internal partial class WeatherJsonContext : JsonSerializerContext;
