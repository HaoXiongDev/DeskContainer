using Microsoft.Windows.ApplicationModel.Resources;

namespace DeskContainer.Settings;

internal static class Strings
{
    private static readonly ResourceLoader Loader = new();

    internal static string Get(string key) => Loader.GetString(key);

    internal static string Format(string key, params object[] values) => string.Format(Get(key), values);
}
