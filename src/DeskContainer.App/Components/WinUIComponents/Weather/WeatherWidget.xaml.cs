using System.Net.Http;
using System.Text.Json;
using DeskContainer.Core.ExternalApis.Weather;
using DeskContainer.Windows;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace DeskContainer.App;

public sealed partial class WeatherWidget : UserControl
{
    private const int RefreshMinutes = 10;
    private static readonly WeatherClient s_client = new(new HttpClient { Timeout = TimeSpan.FromSeconds(15) });

    public WeatherWidget() => InitializeComponent();

    internal async Task RefreshAsync(string city, CancellationToken token)
    {
        City.Text = "\u6b63\u5728\u5b9a\u4f4d";
        Temperature.Text = "\u2014";
        Condition.Text = Range.Text = Symbol.Text = "";
        StatusBadge.Visibility = Visibility.Visible;
        Status.Text = "查询中";
        var resolver = new WeatherLocationResolver(SystemLocation.TryGetAsync, s_client.FindCityAsync,
            s_client.GetCurrentCityAsync);
        WeatherSnapshot? last = null;
        int retryMinutes = 1;
        try
        {
            while (!token.IsCancellationRequested)
            {
                long started = Environment.TickCount64;
                int minutes = RefreshMinutes;
                try
                {
                    (WeatherLocation? location, bool isFallback) = await resolver.ResolveAsync(city, token);
                    token.ThrowIfCancellationRequested();
                    if (location is null)
                    {
                        City.Text = city;
                        Temperature.Text = "\u2014";
                        Condition.Text = Range.Text = Symbol.Text = "";
                        StatusBadge.Visibility = Visibility.Visible;
                        Status.Text = "\u672a\u627e\u5230\u57ce\u5e02";
                        last = null;
                        await Task.Delay(TimeSpan.FromMinutes(RefreshMinutes), token);
                        continue;
                    }
                    WeatherSnapshot weather = await s_client.GetWeatherAsync(location, token);
                    token.ThrowIfCancellationRequested();
                    last = weather;
                    City.Text = location.Name;
                    Temperature.Text = $"{weather.Temperature:0}°";
                    Status.Text = "\u5907\u7528\u57ce\u5e02";
                    StatusBadge.Visibility = isFallback ? Visibility.Visible : Visibility.Collapsed;
                    Condition.Text = weather.Condition;
                    Range.Text = $"最高 {weather.High:0}°   最低 {weather.Low:0}°";
                    Symbol.Text = weather.Code switch
                    {
                        0 => weather.IsDay ? "☀️" : "🌙",
                        1 or 2 => weather.IsDay ? "🌤️" : "☁️",
                        3 => "☁️",
                        45 or 48 => "🌫️",
                        71 or 73 or 75 or 77 or 85 or 86 => "🌨️",
                        95 or 96 or 99 => "⛈️",
                        _ => "🌧️",
                    };
                    retryMinutes = 1;
                }
                catch (Exception error) when (error is HttpRequestException or IOException or JsonException or
                    InvalidDataException or OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    StatusBadge.Visibility = Visibility.Visible;
                    Status.Text = last is null ? "稍后重试" : "缓存";
                    minutes = retryMinutes;
                    retryMinutes = Math.Min(RefreshMinutes, retryMinutes * 2);
                    AppLog.Write("WARN", "天气查询失败，将自动重试。", error);
                }
                TimeSpan elapsed = TimeSpan.FromMilliseconds(Environment.TickCount64 - started);
                TimeSpan remaining = TimeSpan.FromMinutes(minutes) - elapsed;
                if (remaining > TimeSpan.Zero)
                {
                    await Task.Delay(remaining, token);
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception error)
        {
            AppLog.Write("ERROR", "天气组件刷新失败。", error);
        }
    }
}
