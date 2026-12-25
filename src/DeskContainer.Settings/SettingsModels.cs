using System.Diagnostics;
using DeskContainer.Core;
using Microsoft.UI.Reactor;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.UI;

namespace DeskContainer.Settings;

internal sealed class SettingsSession
{
    public SettingsSession(
        string configPath,
        string layoutPath,
        nint desktopOwner,
        Process parent,
        AppSettings initialSettings,
        string? initialNotice,
        bool showGeneral)
    {
        ConfigPath = configPath;
        LayoutPath = layoutPath;
        StartupExecutable = Path.Combine(Path.GetDirectoryName(configPath)!, "DeskContainer.exe");
        DesktopOwner = desktopOwner;
        Parent = parent;
        InitialSettings = initialSettings;
        InitialNotice = initialNotice;
        ShowGeneral = showGeneral;
    }

    public string ConfigPath { get; }
    public string LayoutPath { get; }
    public string StartupExecutable { get; }
    public nint DesktopOwner { get; }
    public Process Parent { get; }
    public AppSettings InitialSettings { get; }
    public string? InitialNotice { get; }
    public bool ShowGeneral { get; }
    public Action? FlushBeforeClose { get; set; }

    public void OnWindowClosed() => FlushBeforeClose?.Invoke();
}

internal enum SettingId
{
    Opacity,
    Theme,
    IconStyle,
    Corner,
    Snap,
    ScreenEdge,
    ScreenGap,
    Glow,
    Distances,
    Collapse,
    Size,
    Rename,
    Language,
    Startup,
    Diagnostics,
    Config,
    Reset,
}

internal enum StatusSeverity
{
    Informational,
    Success,
    Warning,
    Error,
}

internal sealed record StatusBannerState(
    bool IsOpen,
    string Title,
    string Message,
    StatusSeverity Severity);

internal sealed record StartupBannerState(
    bool IsOpen,
    string Title,
    string Message,
    StatusSeverity Severity,
    string? ActionText);

internal sealed record StartupUiState(
    string Description,
    StartupBannerState Banner);

internal sealed record DiagnosticsUiState(
    bool? Enabled,
    bool IsBusy,
    string Description);

internal sealed record GroupRowItem(
    Guid Id,
    string Title,
    int ItemCount);

internal sealed record GroupsUiState(
    IReadOnlyList<GroupRowItem> Items,
    string HeaderText,
    bool Loaded);

internal sealed record SearchSettingEntry(
    SettingId Id,
    string Title,
    string Keywords,
    int PageIndex);

internal sealed record FocusRequest(
    SettingId Id,
    int Nonce);

internal sealed record AppearancePageProps(
    AppSettings Settings,
    int TransparencyPercent,
    ElementTheme ActualTheme,
    bool IsHighContrast,
    FocusRequest? FocusRequest,
    Action<int> OnTransparencyChanging,
    Action OnTransparencyCommit,
    Action<GroupTheme> OnThemeChanged,
    Action<IconStyle> OnIconStyleChanged,
    Action<GroupCornerStyle> OnCornerStyleChanged);

internal sealed record LayoutPageProps(
    AppSettings Settings,
    int SnapGap,
    int SnapDistance,
    int ReleaseDistance,
    bool SnapExpanded,
    bool CollapseExpanded,
    FocusRequest? FocusRequest,
    Action<bool> OnSnapExpandedChanged,
    Action<bool> OnCollapseExpandedChanged,
    Action<bool> OnSnapEnabledChanged,
    Action<bool> OnScreenEdgeChanged,
    Action<bool> OnKeepScreenGapChanged,
    Action<bool> OnGlowEnabledChanged,
    Action<int, int, int> OnSnapNumbersChanging,
    Action OnSnapNumbersCommit,
    Action<bool> OnCollapseEnabledChanged,
    Action<CollapseAnimationSpeed> OnCollapseSpeedChanged,
    Action<int, int> OnNewGroupSizeChanged);

internal sealed record GroupsPageProps(
    GroupsUiState GroupsState,
    FocusRequest? FocusRequest,
    Action OnRefresh,
    Action<Guid, string> OnDraftChanged,
    Func<Guid, string, bool, bool> OnCommit);

internal sealed record GroupEditorRowProps(
    Guid GroupId,
    string InitialTitle,
    int ItemCount,
    Action<Guid, string> OnDraftChanged,
    Func<Guid, string, bool, bool> OnCommit);

internal sealed record GeneralPageProps(
    AppSettings Settings,
    string ConfigPath,
    StartupUiState Startup,
    DiagnosticsUiState Diagnostics,
    FocusRequest? FocusRequest,
    Action<int> OnLanguageChanged,
    Action<bool> OnLaunchAtSignInChanged,
    Action OnRepairStartup,
    Action<bool> OnCrashDiagnosticsChanged,
    Action OnOpenConfigFolder,
    Action OnResetRequested);

internal static class SettingsHelpers
{
    public const int AppearancePageIndex = 0;
    public const int LayoutPageIndex = 1;
    public const int GroupsPageIndex = 2;
    public const int GeneralPageIndex = 3;

    public static SearchSettingEntry[] CreateSearchEntries() =>
    [
        new(SettingId.Opacity, Strings.Get("Opacity/Text"), Strings.Get("OpacityKeywords"), AppearancePageIndex),
        new(SettingId.Theme, Strings.Get("Theme/Text"), Strings.Get("ThemeKeywords"), AppearancePageIndex),
        new(SettingId.IconStyle, Strings.Get("IconStyle/Text"), Strings.Get("IconStyleKeywords"), AppearancePageIndex),
        new(SettingId.Corner, Strings.Get("Corner/Text"), Strings.Get("CornerKeywords"), AppearancePageIndex),
        new(SettingId.Snap, Strings.Get("Snap/Text"), Strings.Get("SnapKeywords"), LayoutPageIndex),
        new(SettingId.ScreenEdge, Strings.Get("ScreenEdge/Text"), Strings.Get("SnapKeywords"), LayoutPageIndex),
        new(SettingId.ScreenGap, Strings.Get("ScreenGap/Text"), Strings.Get("KeepGap") + " " + Strings.Get("ZeroGap"), LayoutPageIndex),
        new(SettingId.Glow, Strings.Get("Glow/Text"), Strings.Get("GlowKeywords"), LayoutPageIndex),
        new(SettingId.Distances, Strings.Get("Distances/Text"), Strings.Get("DistancesKeywords"), LayoutPageIndex),
        new(SettingId.Collapse, Strings.Get("Collapse/Text"), Strings.Get("CollapseKeywords"), LayoutPageIndex),
        new(SettingId.Size, Strings.Get("Size/Text"), Strings.Get("SizeKeywords"), LayoutPageIndex),
        new(SettingId.Rename, Strings.Get("Rename/Text"), Strings.Get("RenameKeywords"), GroupsPageIndex),
        new(SettingId.Language, Strings.Get("DisplayLanguage/Text"), Strings.Get("LanguageKeywords"), GeneralPageIndex),
        new(SettingId.Startup, Strings.Get("Startup/Text"), Strings.Get("StartupKeywords"), GeneralPageIndex),
        new(SettingId.Diagnostics, Strings.Get("Diagnostics/Text"), Strings.Get("DiagnosticsKeywords"), GeneralPageIndex),
        new(SettingId.Config, Strings.Get("Config/Text"), Strings.Get("ConfigKeywords"), GeneralPageIndex),
        new(SettingId.Reset, Strings.Get("Reset/Text"), Strings.Get("ResetKeywords"), GeneralPageIndex),
    ];

    public static IEnumerable<SearchSettingEntry> Search(SearchSettingEntry[] entries, string query)
    {
        string[] tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Length == 0
            ? []
            : entries.Where(entry => tokens.All(token =>
                entry.Title.Contains(token, StringComparison.OrdinalIgnoreCase) ||
                entry.Keywords.Contains(token, StringComparison.OrdinalIgnoreCase)));
    }

    public static WindowTitleBarTheme ToTitleBarTheme(GroupTheme theme) => theme switch
    {
        GroupTheme.Light => WindowTitleBarTheme.Light,
        GroupTheme.Dark => WindowTitleBarTheme.Dark,
        _ => WindowTitleBarTheme.UseDefaultAppMode,
    };

    public static ElementTheme ToElementTheme(GroupTheme theme) => theme switch
    {
        GroupTheme.Light => ElementTheme.Light,
        GroupTheme.Dark => ElementTheme.Dark,
        _ => ElementTheme.Default,
    };

    public static InfoBarSeverity ToInfoBarSeverity(StatusSeverity severity) => severity switch
    {
        StatusSeverity.Success => InfoBarSeverity.Success,
        StatusSeverity.Warning => InfoBarSeverity.Warning,
        StatusSeverity.Error => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Informational,
    };

    public static Color ToColor(uint color, byte alpha) =>
        Color.FromArgb(alpha, (byte)(color & 255), (byte)(color >> 8 & 255), (byte)(color >> 16 & 255));

    public static int ClampToInt(double value, int minimum, int maximum) =>
        Math.Clamp((int)Math.Round(value), minimum, maximum);

    public static AppSettings WithLanguage(AppSettings current, string? language) =>
        new()
        {
            SettingsLanguage = language,
            LaunchAtSignIn = current.LaunchAtSignIn,
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            Appearance = current.Appearance,
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        };

    public static AppSettings WithLaunchAtSignIn(AppSettings current, bool launchAtSignIn) =>
        new()
        {
            SettingsLanguage = current.SettingsLanguage,
            LaunchAtSignIn = launchAtSignIn,
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            Appearance = current.ResolveAppearance(),
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        };

    public static AppSettings WithCollapse(AppSettings current, bool enabled, CollapseAnimationSpeed speed) =>
        new()
        {
            SettingsLanguage = current.SettingsLanguage,
            LaunchAtSignIn = current.LaunchAtSignIn,
            EnableCollapse = enabled,
            CollapseAnimationSpeed = speed,
            Appearance = current.Appearance,
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        };

    public static AppSettings WithAppearance(
        AppSettings current,
        GroupTheme? theme = null,
        IconStyle? iconStyle = null,
        GroupCornerStyle? cornerStyle = null,
        int? transparency = null)
    {
        var previous = current.ResolveAppearance();
        return new AppSettings
        {
            SettingsLanguage = current.SettingsLanguage,
            LaunchAtSignIn = current.LaunchAtSignIn,
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            Appearance = new GroupAppearanceSettings
            {
                Theme = theme ?? previous.Theme,
                IconStyle = iconStyle ?? previous.IconStyle,
                CornerStyle = cornerStyle ?? previous.CornerStyle,
                BackgroundTransparency = transparency ?? previous.BackgroundTransparency,
            },
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        };
    }

    public static AppSettings WithGroupSnap(
        AppSettings current,
        bool? enabled = null,
        bool? glowEnabled = null,
        int? gap = null,
        int? snapDistance = null,
        int? releaseDistance = null,
        bool? screenEdgeEnabled = null,
        bool? keepScreenGap = null)
    {
        var previous = current.GroupSnap;
        return new AppSettings
        {
            SettingsLanguage = current.SettingsLanguage,
            LaunchAtSignIn = current.LaunchAtSignIn,
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            Appearance = current.ResolveAppearance(),
            GroupSnap = new GroupSnapSettings
            {
                Enabled = enabled ?? previous.Enabled,
                GlowEnabled = glowEnabled ?? previous.GlowEnabled,
                ScreenEdgeEnabled = screenEdgeEnabled ?? previous.ScreenEdgeEnabled,
                KeepScreenGap = keepScreenGap ?? previous.KeepScreenGap,
                GapDip = gap ?? previous.GapDip,
                SnapDistanceDip = snapDistance ?? previous.SnapDistanceDip,
                ReleaseDistanceDip = releaseDistance ?? previous.ReleaseDistanceDip,
            },
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        };
    }

    public static AppSettings WithNewGroup(AppSettings current, int? width = null, int? height = null)
    {
        var previous = current.NewGroup;
        return new AppSettings
        {
            SettingsLanguage = current.SettingsLanguage,
            LaunchAtSignIn = current.LaunchAtSignIn,
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            Appearance = current.ResolveAppearance(),
            GroupSnap = current.GroupSnap,
            NewGroup = new NewGroupSettings
            {
                WidthDip = width ?? previous.WidthDip,
                HeightDip = height ?? previous.HeightDip,
                CornerStyle = previous.CornerStyle,
            },
            Groups = current.Groups,
        };
    }
}
