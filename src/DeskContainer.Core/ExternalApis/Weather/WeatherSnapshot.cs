namespace DeskContainer.Core.ExternalApis.Weather;

public sealed record WeatherLocation(string Name, double Latitude, double Longitude);

public sealed record WeatherSnapshot(DateTime LocalTime, double Temperature, double High, double Low, int Code, bool IsDay)
{
    public string Condition => Code switch
    {
        0 => "晴",
        1 => "晴间多云",
        2 => "多云",
        3 => "阴",
        45 or 48 => "雾",
        51 or 53 or 55 => "毛毛雨",
        56 or 57 or 66 or 67 => "冻雨",
        61 => "小雨",
        63 => "中雨",
        65 => "大雨",
        71 or 73 or 75 or 77 => "降雪",
        80 or 81 or 82 => "阵雨",
        85 or 86 => "阵雪",
        95 => "雷雨",
        96 or 99 => "雷雨伴冰雹",
        _ => "未知天气",
    };
}
