namespace DeskContainer.Core;

public static class SettingsLanguages
{
    private static readonly string?[] Options = [null, "zh-Hans", "zh-Hant", "en-US"];

    public static int IndexOf(string? preference) => Math.Max(0, Array.IndexOf(Options, preference));

    public static string? At(int index) => Options[index];

    public static string Resolve(string? preference, string systemLanguage)
    {
        if (At(IndexOf(preference)) is { } language) return language;

        return systemLanguage.ToLowerInvariant().Split('-') switch
        {
            ["zh", "hant" or "tw" or "hk" or "mo", ..] => "zh-Hant",
            ["zh", ..] => "zh-Hans",
            _ => "en-US",
        };
    }
}
