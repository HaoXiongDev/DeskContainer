using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using VirtualKey = Windows.System.VirtualKey;
using Windows.UI;
using WinRT.Interop;
using IoPath = System.IO.Path;

namespace DeskContainer.Settings;

public sealed partial class SettingsWindow : Window
{
    private readonly string _configPath;
    private readonly string _layoutPath;
    private readonly string _startupExecutable;
    private readonly nint _desktopOwner;
    private readonly Dictionary<Guid, GroupEditorRow> _editors = [];
    private readonly DispatcherQueueTimer _transparencySaveTimer;
    private readonly DispatcherQueueTimer _snapSaveTimer;
    private readonly DispatcherQueueTimer _statusHideTimer;
    private readonly SearchSettingEntry[] _searchEntries;
    private AppSettings _currentSettings;
    private GroupTheme _theme;
    private int _suppressDepth;
    private int _currentNavigationIndex = -1;
    private bool _transparencyDirty;
    private bool _snapDirty;
    private bool _dialogOpen;

    public SettingsWindow(string configPath, string layoutPath, nint desktopOwner)
        : this(configPath, layoutPath, desktopOwner,
            AppSettingsStore.LoadOrCreate(IoPath.GetDirectoryName(configPath)!, out string? notice), notice)
    {
    }

    internal SettingsWindow(string configPath, string layoutPath, nint desktopOwner, AppSettings settings, string? notice)
    {
        _configPath = configPath;
        _layoutPath = layoutPath;
        _startupExecutable = IoPath.Combine(IoPath.GetDirectoryName(configPath)!, "DeskContainer.exe");
        _desktopOwner = desktopOwner;

        _transparencySaveTimer = CreateTimer(220, FlushPendingTransparency);
        _snapSaveTimer = CreateTimer(220, FlushPendingSnap);
        _statusHideTimer = CreateTimer(3500, HideStatus);
        _currentSettings = settings;

        RunSuppressed(InitializeComponent);
        Title = Strings.Get("WindowTitle");
        RefreshDiagnostics();
        BackgroundTransparency.Maximum = GroupAppearanceSettings.MaximumBackgroundTransparency;
        ConfigPathText.Text = _configPath;
        ToolTipService.SetToolTip(ConfigPathText, _configPath);
        _searchEntries =
        [
            new(Strings.Get("Opacity/Text"), Strings.Get("OpacityKeywords"), 0, RowOpacity, BackgroundTransparency),
            new(Strings.Get("Theme/Text"), Strings.Get("ThemeKeywords"), 0, RowTheme, ThemeSelector),
            new(Strings.Get("IconStyle/Text"), Strings.Get("IconStyleKeywords"), 0, RowIconStyle, IconStyleSelector),
            new(Strings.Get("Corner/Text"), Strings.Get("CornerKeywords"), 0, RowCorner, CornerStyleSegmented),
            new(Strings.Get("Snap/Text"), Strings.Get("SnapKeywords"), 1, RowSnap, SnapEnabled),
            new(Strings.Get("ScreenEdge/Text"), Strings.Get("SnapKeywords"), 1, ScreenEdgeRow, ScreenEdgeEnabled),
            new(Strings.Get("ScreenGap/Text"), Strings.Get("KeepGap/Content") + " " + Strings.Get("ZeroGap/Content"), 1, ScreenGapRow, ScreenGapMode),
            new(Strings.Get("Glow/Text"), Strings.Get("GlowKeywords"), 1, GlowRow, GlowEnabled),
            new(Strings.Get("Distances/Text"), Strings.Get("DistancesKeywords"), 1, SnapAdvancedExpander, SnapAdvancedExpander),
            new(Strings.Get("Collapse/Text"), Strings.Get("CollapseKeywords"), 1, CollapseDetailsExpander, CollapseDetailsExpander),
            new(Strings.Get("Size/Text"), Strings.Get("SizeKeywords"), 1, RowSize, GroupWidth),
            new(Strings.Get("Rename/Text"), Strings.Get("RenameKeywords"), 2, GroupsCard),
            new(Strings.Get("DisplayLanguage/Text"), Strings.Get("LanguageKeywords"), 3, RowLanguage, LanguageSelector),
            new(Strings.Get("Startup/Text"), Strings.Get("StartupKeywords"), 3, RowAutoStart, LaunchAtSignIn),
            new(Strings.Get("Diagnostics/Text"), Strings.Get("DiagnosticsKeywords"), 3, RowDiagnostics, CrashEnabled),
            new(Strings.Get("Config/Text"), Strings.Get("ConfigKeywords"), 3, RowConfig),
            new(Strings.Get("Reset/Text"), Strings.Get("ResetKeywords"), 3, RowReset),
        ];

        BackgroundTransparency.PointerCaptureLost += (_, _) => FlushPendingTransparency();
        BackgroundTransparency.LostFocus += (_, _) => FlushPendingTransparency();
        foreach (var slider in new[] { SnapGap, SnapDistance, ReleaseDistance })
        {
            slider.PointerCaptureLost += (_, _) => FlushPendingSnap();
            slider.LostFocus += (_, _) => FlushPendingSnap();
        }

        if (DesktopCoordinates.GetMonitorAtCursor() is { } monitor)
        {
            var workArea = monitor.WorkArea;
            var bounds = new LayoutRect(workArea.Left, workArea.Top, workArea.Width, workArea.Height)
                .CenteredWindow(LayoutScale.ToPixels(960, monitor.Dpi),
                    LayoutScale.ToPixels(690, monitor.Dpi), LayoutScale.ToPixels(16, monitor.Dpi));
            AppWindow.MoveAndResize(new global::Windows.Graphics.RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
        }

        string icon = IoPath.Combine(AppContext.BaseDirectory, "DeskContainer.ico");
        if (File.Exists(icon))
        {
            AppWindow.SetIcon(icon);
        }

        SystemBackdrop = new MicaBackdrop();
        Closed += OnWindowClosed;
        Display(_currentSettings);
        Navigation.SelectedItem = Navigation.MenuItems[0];
        Navigate(0);

        if (notice is not null)
        {
            ShowStatus(Strings.Get("ReadFailed"), Strings.Get("DefaultNotice"), StatusSeverity.Warning, autoHide: false);
        }
    }

    private bool IsSuppressed => _suppressDepth > 0;

    private DispatcherQueueTimer CreateTimer(int milliseconds, Action callback)
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(milliseconds);
        timer.IsRepeating = false;
        timer.Tick += (_, _) => callback();
        return timer;
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (!IsSuppressed && args.SelectedItem is NavigationViewItem { Tag: string tag } && int.TryParse(tag, out int page))
        {
            Navigate(page);
        }
    }

    private void Navigate(int page)
    {
        if (_currentNavigationIndex == page)
        {
            return;
        }

        CommitPendingGroupEdits();
        FlushPendingTransparency();
        FlushPendingSnap();
        _currentNavigationIndex = page;
        AppearancePage.Visibility = page == 0 ? Visibility.Visible : Visibility.Collapsed;
        LayoutPage.Visibility = page == 1 ? Visibility.Visible : Visibility.Collapsed;
        GroupsPage.Visibility = page == 2 ? Visibility.Visible : Visibility.Collapsed;
        GeneralPage.Visibility = page == 3 ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll.ChangeView(null, 0, null, disableAnimation: true);

        if (page == 2)
        {
            LoadGroups(_currentSettings);
        }
        else if (page == 3)
        {
            RefreshStartupRegistration();
        }
    }

    private void OnSearchTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason == AutoSuggestionBoxTextChangeReason.UserInput)
        {
            sender.ItemsSource = Search(sender.Text).Select(entry => entry.Title).ToArray();
        }
    }

    private void OnSearchSubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        var entry = args.ChosenSuggestion is string title
            ? _searchEntries.FirstOrDefault(item => item.Title == title)
            : Search(args.QueryText).FirstOrDefault();
        if (entry is null)
        {
            return;
        }

        Navigation.SelectedItem = Navigation.MenuItems[entry.PageIndex];
        Navigate(entry.PageIndex);
        if (entry.Target is Expander expander && expander.IsEnabled)
        {
            expander.IsExpanded = true;
        }

        RootGrid.UpdateLayout();
        entry.Target.StartBringIntoView();
        entry.FocusTarget?.Focus(FocusState.Programmatic);
    }

    private IEnumerable<SearchSettingEntry> Search(string query)
    {
        var tokens = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Length == 0 ? [] : _searchEntries.Where(entry => tokens.All(token =>
            entry.Title.Contains(token, StringComparison.OrdinalIgnoreCase) ||
            entry.Keywords.Contains(token, StringComparison.OrdinalIgnoreCase)));
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        // Hide before WinUI releases the content so the empty window cannot flash white.
        AppWindow.Hide();
        _statusHideTimer.Stop();
        FlushPendingTransparency();
        FlushPendingSnap();
        CommitPendingGroupEdits();
        PostPreview(0);
    }

    private void Display(AppSettings settings)
    {
        RunSuppressed(() =>
        {
            LanguageSelector.SelectedIndex = SettingsLanguages.IndexOf(settings.SettingsLanguage);
            LaunchAtSignIn.IsOn = settings.LaunchAtSignIn;
            SnapEnabled.IsOn = settings.GroupSnap.Enabled;
            ScreenEdgeEnabled.IsOn = settings.GroupSnap.ScreenEdgeEnabled;
            ScreenGapMode.SelectedIndex = settings.GroupSnap.KeepScreenGap ? 0 : 1;
            GlowEnabled.IsOn = settings.GroupSnap.GlowEnabled;
            PopulateCollapseSettings(settings);

            SnapGap.Maximum = Math.Max(32, settings.GroupSnap.GapDip);
            SnapDistance.Maximum = Math.Max(40, settings.GroupSnap.SnapDistanceDip);
            ReleaseDistance.Maximum = Math.Max(60, settings.GroupSnap.ReleaseDistanceDip);
            ReleaseDistance.Minimum = 0;

            SnapGap.Value = settings.GroupSnap.GapDip;
            SnapDistance.Value = settings.GroupSnap.SnapDistanceDip;
            ReleaseDistance.Minimum = settings.GroupSnap.SnapDistanceDip;
            ReleaseDistance.Value = settings.GroupSnap.ReleaseDistanceDip;
            UpdateSnapReadouts(settings.GroupSnap.GapDip, settings.GroupSnap.SnapDistanceDip, settings.GroupSnap.ReleaseDistanceDip);

            GroupWidth.Value = settings.NewGroup.WidthDip;
            GroupHeight.Value = settings.NewGroup.HeightDip;

            var appearance = settings.ResolveAppearance();
            _theme = appearance.Theme;
            IconStyleSelector.SelectedIndex = (int)appearance.IconStyle;
            CornerStyleSegmented.SelectedIndex = GroupAppearanceSettings.GetCornerRadiusDip(appearance.CornerStyle) > 0 ? 0 : 1;
            BackgroundTransparency.Value = GroupAppearanceSettings.ClampBackgroundTransparency(appearance.BackgroundTransparency);
        });

        _transparencyDirty = false;
        _transparencySaveTimer.Stop();
        _snapDirty = false;
        _snapSaveTimer.Stop();
        UpdateSnapDependentState();
        UpdateSnapSummary(settings.GroupSnap.GapDip, settings.GroupSnap.SnapDistanceDip, settings.GroupSnap.ReleaseDistanceDip);
        ApplyTheme();
    }

    internal void ShowGeneral() => Navigation.SelectedItem = Navigation.MenuItems[3];

    private void OnLanguageChanged(object sender, SelectionChangedEventArgs args)
    {
        int index = LanguageSelector.SelectedIndex;
        if (IsSuppressed || index < 0 || index == SettingsLanguages.IndexOf(_currentSettings.SettingsLanguage))
        {
            return;
        }

        if (!TryPersist(current => new AppSettings
        {
            SettingsLanguage = SettingsLanguages.At(index),
            LaunchAtSignIn = current.LaunchAtSignIn,
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            Appearance = current.Appearance,
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        }))
        {
            RunSuppressed(() => LanguageSelector.SelectedIndex = SettingsLanguages.IndexOf(_currentSettings.SettingsLanguage));
            return;
        }

        RestartSettings();
    }

    private void RestartSettings()
    {
        Environment.ExitCode = DesktopAppearance.RestartSettingsExitCode;
        DispatcherQueue.TryEnqueue(() => Close());
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (IsSuppressed || ThemeSelector.SelectedIndex < 0)
        {
            return;
        }

        var next = ThemeSelector.SelectedIndex switch
        {
            1 => GroupTheme.Light,
            2 => GroupTheme.Dark,
            _ => GroupTheme.System,
        };

        if (next != _theme)
        {
            SetThemeWithPersistence(next);
        }
    }

    private bool SetThemeWithPersistence(GroupTheme nextTheme)
    {
        var previousTheme = _theme;
        _theme = nextTheme;
        ApplyTheme();

        int transparency = FlushPendingTransparencyValue();
        if (!TryPersist(current => WithAppearance(current, theme: nextTheme, transparency: transparency)))
        {
            _theme = previousTheme;
            ApplyTheme();
            return false;
        }

        return true;
    }

    private void OnIconStyleChanged(object sender, SelectionChangedEventArgs args)
    {
        int index = ((ComboBox)sender).SelectedIndex;
        if (IsSuppressed || index < 0) return;
        var previous = _currentSettings.ResolveAppearance().IconStyle;
        if (index == (int)previous) return;
        int transparency = FlushPendingTransparencyValue();
        if (!TryPersist(current => WithAppearance(current, iconStyle: (IconStyle)index, transparency: transparency)))
            RunSuppressed(() => IconStyleSelector.SelectedIndex = (int)previous);
    }

    private void OnCornerStyleChanged(object sender, SelectionChangedEventArgs args)
    {
        int selectedIndex = ((ComboBox)sender).SelectedIndex;
        if (IsSuppressed || selectedIndex < 0)
        {
            return;
        }

        var previousCorner = _currentSettings.ResolveAppearance().CornerStyle;
        var nextCorner = selectedIndex == 0 ? GroupCornerStyle.Small : GroupCornerStyle.Square;
        UpdateTransparencyPreview();

        int transparency = FlushPendingTransparencyValue();
        if (!TryPersist(current => WithAppearance(current, cornerStyle: nextCorner, transparency: transparency)))
        {
            RunSuppressed(() => CornerStyleSegmented.SelectedIndex = GroupAppearanceSettings.GetCornerRadiusDip(previousCorner) > 0 ? 0 : 1);
            UpdateTransparencyPreview();
        }
    }

    private void OnTransparencyChanged(object? sender, RangeBaseValueChangedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        UpdateTransparencyPreview();
        _transparencyDirty = true;
        PostPreview((nuint)Math.Round(args.NewValue) + 1);
        _transparencySaveTimer.Stop();
        _transparencySaveTimer.Start();
    }

    private void FlushPendingTransparency()
    {
        _transparencySaveTimer.Stop();
        if (!_transparencyDirty)
        {
            return;
        }

        int target = GroupAppearanceSettings.ClampBackgroundTransparency((int)Math.Round(BackgroundTransparency.Value));
        _transparencyDirty = false;
        int previous = _currentSettings.ResolveAppearance().BackgroundTransparency;
        if (target == previous)
        {
            PostPreview(0);
            return;
        }

        if (!TryPersist(current => WithAppearance(current, transparency: target)))
        {
            RunSuppressed(() => BackgroundTransparency.Value = previous);
            UpdateTransparencyPreview();
            PostPreview(0);
        }
    }

    private int FlushPendingTransparencyValue()
    {
        _transparencySaveTimer.Stop();
        _transparencyDirty = false;
        return GroupAppearanceSettings.ClampBackgroundTransparency((int)Math.Round(BackgroundTransparency.Value));
    }

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = _theme switch
        {
            GroupTheme.Light => ElementTheme.Light,
            GroupTheme.Dark => ElementTheme.Dark,
            _ => ElementTheme.Default,
        };
        RunSuppressed(() => ThemeSelector.SelectedIndex = _theme switch
        {
            GroupTheme.Light => 1,
            GroupTheme.Dark => 2,
            _ => 0,
        });
        UpdateTransparencyPreview();
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => UpdateTransparencyPreview();

    private void UpdateTransparencyPreview()
    {
        if (IsSuppressed || CurrentPreview is null)
        {
            return;
        }

        int percent = GroupAppearanceSettings.ClampBackgroundTransparency((int)Math.Round(BackgroundTransparency.Value));
        TransparencyValue.Text = $"{percent}%";

        bool light = RootGrid.ActualTheme == ElementTheme.Light;
        var palette = GroupPalette.ForTheme(light);
        byte bodyAlpha = (byte)GroupAppearanceSettings.GetBackgroundAlpha(percent);
        byte headerAlpha = (byte)GroupAppearanceSettings.GetTitleBarAlpha(percent);
        int radius = GroupAppearanceSettings.GetCornerRadiusDip(
            CornerStyleSegmented.SelectedIndex == 0 ? GroupCornerStyle.Small : GroupCornerStyle.Square);
        CurrentPreview.CornerRadius = new CornerRadius(radius);
        CurrentPreviewHeader.CornerRadius = new CornerRadius(radius, radius, 0, 0);
        CurrentPreviewBody.CornerRadius = new CornerRadius(0, 0, radius, radius);
        CurrentPreview.BorderBrush = new SolidColorBrush(light ? Color.FromArgb(196, 255, 255, 255) : Color.FromArgb(52, 255, 255, 255));
        CurrentPreviewHeader.Background = new SolidColorBrush(ToColor(palette.Header, headerAlpha));
        CurrentPreviewBody.Background = new SolidColorBrush(ToColor(palette.Body, bodyAlpha));
        var titleBrush = new SolidColorBrush(ToColor(palette.Text, 255));
        PreviewTitle.Foreground = titleBrush;
        PreviewCount.Foreground = titleBrush;
    }

    private void OnSnapEnabledToggled(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        bool enabled = SnapEnabled.IsOn;
        UpdateSnapDependentState();
        if (!TryPersist(current => WithGroupSnap(current, enabled: enabled)))
        {
            RunSuppressed(() => SnapEnabled.IsOn = !enabled);
            UpdateSnapDependentState();
        }
    }

    private void OnScreenEdgeToggled(object sender, RoutedEventArgs args)
    {
        if (IsSuppressed) return;
        bool enabled = ScreenEdgeEnabled.IsOn;
        if (!TryPersist(current => WithGroupSnap(current, screenEdgeEnabled: enabled)))
        {
            RunSuppressed(() => ScreenEdgeEnabled.IsOn = !enabled);
        }
        UpdateSnapDependentState();
    }

    private void OnScreenGapChanged(object sender, SelectionChangedEventArgs args)
    {
        if (IsSuppressed || ScreenGapMode.SelectedIndex < 0) return;
        bool keepGap = ScreenGapMode.SelectedIndex == 0;
        if (keepGap != _currentSettings.GroupSnap.KeepScreenGap &&
            !TryPersist(current => WithGroupSnap(current, keepScreenGap: keepGap)))
        {
            RunSuppressed(() => ScreenGapMode.SelectedIndex = _currentSettings.GroupSnap.KeepScreenGap ? 0 : 1);
        }
    }

    private void OnGlowEnabledToggled(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        bool enabled = GlowEnabled.IsOn;
        if (!TryPersist(current => WithGroupSnap(current, glowEnabled: enabled)))
        {
            RunSuppressed(() => GlowEnabled.IsOn = !enabled);
        }
    }

    private void UpdateSnapDependentState()
    {
        bool enabled = SnapEnabled.IsOn;
        ScreenEdgeEnabled.IsEnabled = enabled;
        ScreenEdgeRow.Opacity = enabled ? 1.0 : 0.48;
        ScreenGapMode.IsEnabled = enabled && ScreenEdgeEnabled.IsOn;
        ScreenGapRow.Opacity = ScreenGapMode.IsEnabled ? 1.0 : 0.48;
        GlowEnabled.IsEnabled = enabled;
        GlowRow.Opacity = enabled ? 1.0 : 0.48;
        SnapAdvancedExpander.IsEnabled = enabled;
        if (!enabled)
        {
            SnapAdvancedExpander.IsExpanded = false;
        }
    }

    private void OnSnapSliderChanged(object? sender, RangeBaseValueChangedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        int gap = ClampToInt(Math.Round(SnapGap.Value), 0, 10_000);
        int snapDistance = ClampToInt(Math.Round(SnapDistance.Value), 0, 10_000);
        int releaseDistance = ClampToInt(Math.Round(ReleaseDistance.Value), snapDistance, 10_000);

        RunSuppressed(() =>
        {
            ReleaseDistance.Minimum = snapDistance;
            if ((int)Math.Round(ReleaseDistance.Value) != releaseDistance)
            {
                ReleaseDistance.Value = releaseDistance;
            }
        });

        UpdateSnapReadouts(gap, snapDistance, releaseDistance);
        UpdateSnapSummary(gap, snapDistance, releaseDistance);

        _snapDirty = true;
        _snapSaveTimer.Stop();
        _snapSaveTimer.Start();
    }

    private void FlushPendingSnap()
    {
        _snapSaveTimer.Stop();
        if (!_snapDirty)
        {
            return;
        }

        _snapDirty = false;
        int gap = ClampToInt(Math.Round(SnapGap.Value), 0, 10_000);
        int snapDistance = ClampToInt(Math.Round(SnapDistance.Value), 0, 10_000);
        int releaseDistance = ClampToInt(Math.Round(ReleaseDistance.Value), snapDistance, 10_000);

        var previous = _currentSettings.GroupSnap;
        if (gap == previous.GapDip && snapDistance == previous.SnapDistanceDip && releaseDistance == previous.ReleaseDistanceDip)
        {
            return;
        }

        if (!TryPersist(current => WithGroupSnap(current, gap: gap, snapDistance: snapDistance, releaseDistance: releaseDistance)))
        {
            RestoreSnapNumbers(previous);
        }
    }

    private void UpdateSnapReadouts(int gap, int snapDistance, int releaseDistance)
    {
        SnapGapValue.Text = $"{gap} px";
        SnapDistanceValue.Text = $"{snapDistance} px";
        ReleaseDistanceValue.Text = $"{releaseDistance} px";
    }

    private void RestoreSnapNumbers(GroupSnapSettings snap)
    {
        RunSuppressed(() =>
        {
            ReleaseDistance.Minimum = 0;
            SnapGap.Value = snap.GapDip;
            SnapDistance.Value = snap.SnapDistanceDip;
            ReleaseDistance.Minimum = snap.SnapDistanceDip;
            ReleaseDistance.Value = snap.ReleaseDistanceDip;
        });
        UpdateSnapReadouts(snap.GapDip, snap.SnapDistanceDip, snap.ReleaseDistanceDip);
        UpdateSnapSummary(snap.GapDip, snap.SnapDistanceDip, snap.ReleaseDistanceDip);
    }

    private void UpdateSnapSummary(int gap, int snapDistance, int releaseDistance) =>
        SnapSummaryText.Text = Strings.Format("SnapSummary", gap, snapDistance, releaseDistance);

    private void PopulateCollapseSettings(AppSettings settings)
    {
        CollapseEnabled.IsOn = settings.EnableCollapse;
        CollapseSpeedSegmented.IsEnabled = settings.EnableCollapse;
        CollapseSpeedSegmented.Opacity = settings.EnableCollapse ? 1.0 : 0.48;
        CollapseSpeedSegmented.SelectedIndex = settings.CollapseAnimationSpeed == CollapseAnimationSpeed.Fast ? 0 : 1;
        string speed = settings.CollapseAnimationSpeed == CollapseAnimationSpeed.Fast ? Strings.Get("Fast/Content") : Strings.Get("Moderate/Content");
        CollapseSummaryText.Text = settings.EnableCollapse ? Strings.Format("CollapseSummary", speed) : Strings.Get("Off");
    }

    private void OnCollapseEnabledChanged(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed || CollapseEnabled.IsOn == _currentSettings.EnableCollapse)
        {
            return;
        }

        bool enabled = CollapseEnabled.IsOn;
        TryPersist(current => WithCollapse(current, enabled, current.CollapseAnimationSpeed));
        RunSuppressed(() => PopulateCollapseSettings(_currentSettings));
    }

    private void OnCollapseSpeedChanged(object sender, SelectionChangedEventArgs args)
    {
        int selectedIndex = ((ComboBox)sender).SelectedIndex;
        if (IsSuppressed || selectedIndex < 0)
        {
            return;
        }

        var speed = selectedIndex == 0 ? CollapseAnimationSpeed.Fast : CollapseAnimationSpeed.Moderate;
        if (speed == _currentSettings.CollapseAnimationSpeed)
        {
            return;
        }

        TryPersist(current => WithCollapse(current, current.EnableCollapse, speed));
        RunSuppressed(() => PopulateCollapseSettings(_currentSettings));
    }

    private static AppSettings WithCollapse(AppSettings current, bool enabled, CollapseAnimationSpeed speed) =>
        new()
        {
            LaunchAtSignIn = current.LaunchAtSignIn,
            EnableCollapse = enabled,
            CollapseAnimationSpeed = speed,
            Appearance = current.Appearance,
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            SettingsLanguage = current.SettingsLanguage,
            Groups = current.Groups,
        };

    private void OnNewGroupSizeChanged(object? sender, NumberBoxValueChangedEventArgs args)
    {
        if (IsSuppressed || double.IsNaN(GroupWidth.Value) || double.IsNaN(GroupHeight.Value))
        {
            return;
        }

        int width = ClampToInt(GroupWidth.Value, 140, 10_000);
        int height = ClampToInt(GroupHeight.Value, 100, 10_000);

        RunSuppressed(() =>
        {
            if (GroupWidth.Value != width) GroupWidth.Value = width;
            if (GroupHeight.Value != height) GroupHeight.Value = height;
        });

        var previous = _currentSettings.NewGroup;
        if (width == previous.WidthDip && height == previous.HeightDip)
        {
            return;
        }

        if (!TryPersist(current => WithNewGroup(current, width: width, height: height)))
        {
            RunSuppressed(() =>
            {
                GroupWidth.Value = previous.WidthDip;
                GroupHeight.Value = previous.HeightDip;
            });
        }
    }

    private void OnNumberBoxLostFocus(object? sender, RoutedEventArgs args)
    {
        if (sender is not NumberBox box || !double.IsNaN(box.Value))
        {
            return;
        }

        RunSuppressed(() =>
        {
            if (ReferenceEquals(box, GroupWidth)) box.Value = _currentSettings.NewGroup.WidthDip;
            else if (ReferenceEquals(box, GroupHeight)) box.Value = _currentSettings.NewGroup.HeightDip;
        });
    }

    private void RefreshDiagnostics()
    {
        bool? enabled = LocalDumps.Enabled;
        RunSuppressed(() => CrashEnabled.IsOn = enabled == true);
        CrashEnabled.IsEnabled = enabled.HasValue;
        DiagnosticsDescription.Text = enabled.HasValue
            ? Strings.Get("DumpDescription")
            : Strings.Get("DumpUnavailable");
        ToolTipService.SetToolTip(CrashEnabled, CrashDiagnostics.Folder);
    }

    private async void OnCrashToggled(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed) return;
        bool enabled = CrashEnabled.IsOn;
        CrashEnabled.IsEnabled = false;
        try
        {
            if (enabled) Directory.CreateDirectory(CrashDiagnostics.Folder);
            using var helper = Process.Start(new ProcessStartInfo(Environment.ProcessPath!)
            {
                UseShellExecute = true,
                Verb = "runas",
                Arguments = enabled ? "--enable-local-dumps" : "--disable-local-dumps",
            }) ?? throw new InvalidOperationException(Strings.Get("DumpLaunchFailed"));
            await helper.WaitForExitAsync();
            if (helper.ExitCode != 0 || LocalDumps.Enabled != enabled)
                throw new InvalidOperationException(Strings.Get("DumpUpdateFailed"));
            if (enabled) ShowStatus(Strings.Get("DumpEnabled"), CrashDiagnostics.Folder, StatusSeverity.Success);
            else ShowHud(Strings.Get("DumpDisabled"));
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 1223)
        {
            ShowHud(Strings.Get("Cancelled"));
        }
        catch (Exception error) when (error is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            ShowStatus(Strings.Get("DumpFailed"), error.Message, StatusSeverity.Error, autoHide: false);
        }
        finally
        {
            RefreshDiagnostics();
        }
    }

    private void OnLaunchAtSignInToggled(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        bool enabled = LaunchAtSignIn.IsOn;
        bool saved = false;
        try
        {
            saved = TryPersist(
                current => WithLaunchAtSignIn(current, enabled),
                (_, updated) => SignInStartup.Apply(_startupExecutable, updated.LaunchAtSignIn));
            if (!saved)
            {
                RunSuppressed(() => LaunchAtSignIn.IsOn = !enabled);
            }
        }
        finally
        {
            RefreshStartupRegistration();
        }

        if (saved)
        {
            ShowHud(enabled ? Strings.Get("StartupEnabled") : Strings.Get("StartupDisabled"));
        }
    }

    private void RefreshStartupRegistration()
    {
        try
        {
            var registration = SignInStartup.Read(_startupExecutable);
            switch (registration)
            {
                case StartupRegistration.CurrentExecutable:
                    StartupDescription.Text = Strings.Get("StartupRegistered");
                    HideStartupStatusBar();
                    break;
                case StartupRegistration.Missing:
                    StartupDescription.Text = Strings.Get("StartupDescription");
                    HideStartupStatusBar();
                    break;
                case StartupRegistration.LegacyRegistration:
                    StartupDescription.Text = Strings.Get("StartupDescription");
                    ShowStartupActionBar(
                        StatusSeverity.Informational,
                        Strings.Get("LegacyStartup"),
                        Strings.Get("LegacyDescription"),
                        Strings.Get("Migrate"));
                    break;
                case StartupRegistration.OtherExecutable:
                    StartupDescription.Text = Strings.Get("StartupDescription");
                    ShowStartupActionBar(
                        StatusSeverity.Warning,
                        Strings.Get("OtherStartup"),
                        Strings.Get("OtherDescription"),
                        Strings.Get("UseFolder"));
                    break;
                case StartupRegistration.NeedsRepair:
                    StartupDescription.Text = Strings.Get("StartupDescription");
                    ShowStartupActionBar(
                        StatusSeverity.Warning,
                        Strings.Get("RepairTitle"),
                        Strings.Get("RepairDescription"),
                        Strings.Get("Repair"));
                    break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            StartupDescription.Text = Strings.Get("StartupDescription");
            ShowStartupActionBar(StatusSeverity.Error, Strings.Get("QueryFailed"), exception.Message);
        }
    }

    private void HideStartupStatusBar() => StartupStatusBar.IsOpen = false;

    private void ShowStartupActionBar(StatusSeverity severity, string title, string message, string? actionText = null)
    {
        StartupStatusBar.Title = title;
        StartupStatusBar.Severity = GetSeverity(severity);
        StartupStatusBar.Message = message;
        StartupAction.Content = actionText;
        StartupAction.Visibility = actionText is null ? Visibility.Collapsed : Visibility.Visible;
        StartupStatusBar.IsOpen = true;
    }

    private void OnRepairStartupRegistration(object? sender, RoutedEventArgs args) => RepairStartupRegistration();

    private void RepairStartupRegistration()
    {
        if (TryPersist(current => WithLaunchAtSignIn(current, true),
                (_, _) => SignInStartup.Apply(_startupExecutable, true)))
        {
            RunSuppressed(() => LaunchAtSignIn.IsOn = true);
            ShowHud(Strings.Get("StartupUpdated"));
        }

        RefreshStartupRegistration();
    }

    private void OnOpenConfigFolder(object? sender, RoutedEventArgs args)
    {
        try
        {
            if (File.Exists(_configPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    Arguments = $"/select,\"{_configPath}\"",
                })?.Dispose();
            }
            else
            {
                string directory = IoPath.GetDirectoryName(_configPath) ?? AppContext.BaseDirectory;
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    Arguments = $"\"{directory}\"",
                })?.Dispose();
            }

            ShowHud(Strings.Get("Located"));
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            ShowStatus(Strings.Get("OpenFailed"), exception.Message, StatusSeverity.Error, autoHide: false);
        }
    }

    private async void OnResetRequested(object? sender, RoutedEventArgs args)
    {
        if (_dialogOpen)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            if (!await ConfirmResetAsync())
            {
                return;
            }

            FlushPendingTransparency();
            FlushPendingSnap();
            bool resetLanguage = _currentSettings.SettingsLanguage is not null;
            if (TryPersist(
                    current => new AppSettings { Groups = new Dictionary<Guid, GroupPreferences>(current.Groups) },
                    (current, updated) => current.LaunchAtSignIn != updated.LaunchAtSignIn
                        ? SignInStartup.Apply(_startupExecutable, updated.LaunchAtSignIn)
                        : null))
            {
                Display(_currentSettings);
                RefreshStartupRegistration();
                ShowHud(Strings.Get("Restored"));
                if (resetLanguage) RestartSettings();
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void OnRefreshGroups(object? sender, RoutedEventArgs args)
    {
        CommitPendingGroupEdits();
        LoadGroups(_currentSettings);
        ShowHud(Strings.Get("Synced"));
    }

    private void LoadGroups(AppSettings settings)
    {
        try
        {
            var groups = AppSettingsStore.ReadGroups(_layoutPath);
            _editors.Clear();
            GroupEditors.Children.Clear();
            GroupsCountHeader.Text = groups.Count > 0 ? Strings.Format("GroupCount", groups.Count) : Strings.Get("GroupsLabel");

            if (groups.Count == 0)
            {
                GroupEditors.Children.Add(new TextBlock { Text = Strings.Get("NoGroups"), Margin = new Thickness(0, 8, 0, 0) });
                return;
            }

            for (int i = 0; i < groups.Count; i++)
            {
                var group = groups[i];
                settings.Groups.TryGetValue(group.Id, out var preferences);
                var original = preferences ?? new GroupPreferences(group.Title);
                var rowControl = CreateGroupEditorRow(group.Id, original, group.Members.Count, out var row);
                GroupEditors.Children.Add(rowControl);
                _editors.Add(group.Id, row);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowStatus(Strings.Get("GroupsFailed"), error.Message, StatusSeverity.Warning, autoHide: false);
        }
    }

    private async Task<bool> ConfirmResetAsync()
    {
        var dialog = new ContentDialog
        {
            XamlRoot = RootGrid.XamlRoot,
            RequestedTheme = RootGrid.ActualTheme,
            Title = Strings.Get("ConfirmReset"),
            Content = Strings.Get("ResetDetails"),
            PrimaryButtonText = Strings.Get("Reset/Text"),
            CloseButtonText = Strings.Get("Cancel"),
            DefaultButton = ContentDialogButton.Close,
        };
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }

    private Border CreateGroupEditorRow(Guid groupId, GroupPreferences original, int itemCount, out GroupEditorRow row)
    {
        var caption = new TextBlock { Text = itemCount == 1 ? Strings.Get("OneItem") : Strings.Format("ItemCount", itemCount), VerticalAlignment = VerticalAlignment.Center };
        var input = new TextBox { Text = original.Title, MaxLength = GroupTitleDialog.MaximumLength };
        AutomationProperties.SetName(input, Strings.Format("RenameLabel", original.Title));
        var save = new Button { Content = Strings.Get("Save"), VerticalAlignment = VerticalAlignment.Center };
        var error = new TextBlock { Text = Strings.Get("MissingName"), Visibility = Visibility.Collapsed };
        var editor = new GroupEditorRow(input, error, original);
        row = editor;

        save.Click += (_, _) => CommitGroupEditor(groupId, editor, showSavedFeedback: true);
        input.KeyDown += (_, args) =>
        {
            if (args.Key == VirtualKey.Enter)
            {
                args.Handled = true;
                CommitGroupEditor(groupId, editor, showSavedFeedback: true);
            }
            else if (args.Key == VirtualKey.Escape)
            {
                args.Handled = true;
                input.Text = editor.Initial.Title;
                error.Visibility = Visibility.Collapsed;
            }
        };

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(caption, 1);
        Grid.SetColumn(save, 2);
        grid.Children.Add(input);
        grid.Children.Add(caption);
        grid.Children.Add(save);
        var stack = new StackPanel { Spacing = 4 };
        stack.Children.Add(grid);
        stack.Children.Add(error);
        return new Border { Style = (Style)RootGrid.Resources["SettingCard"], Child = stack };
    }

    private void CommitPendingGroupEdits()
    {
        foreach (var (id, row) in _editors)
        {
            CommitGroupEditor(id, row, showSavedFeedback: false);
        }
    }

    private bool CommitGroupEditor(Guid groupId, GroupEditorRow row, bool showSavedFeedback)
    {
        string? trimmed = row.Input.Text?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            row.ErrorLabel.Visibility = Visibility.Visible;
            return false;
        }

        row.ErrorLabel.Visibility = Visibility.Collapsed;
        if (trimmed == row.Initial.Title)
        {
            if (row.Input.Text != trimmed)
            {
                row.Input.Text = trimmed;
            }

            return true;
        }

        var updatedPreferences = row.Initial with { Title = trimmed };
        if (TryPersist(current => current.WithGroupTitle(groupId, trimmed)))
        {
            row.Initial = updatedPreferences;
            row.Input.Text = trimmed;
            if (showSavedFeedback)
            {
                ShowHud(Strings.Format("Renamed", trimmed));
            }

            return true;
        }

        row.Input.Text = row.Initial.Title;
        return false;
    }

    private bool TryPersist(
        Func<AppSettings, AppSettings> updater,
        Func<AppSettings, AppSettings, Action?>? externalChange = null)
    {
        try
        {
            _currentSettings = AppSettingsStore.Update(_configPath, updater, externalChange);
            PostPreview(0);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or SecurityException)
        {
            ShowStatus(Strings.Get("SaveFailed"), exception.Message, StatusSeverity.Error, autoHide: false);
            return false;
        }
    }

    private void PostPreview(nuint value)
    {
        if (_desktopOwner != 0)
        {
            Win32.PostMessage(_desktopOwner, DesktopAppearance.TransparencyPreviewMessage, value, Environment.ProcessId);
        }
    }

    private void RunSuppressed(Action action)
    {
        _suppressDepth++;
        try
        {
            action();
        }
        finally
        {
            _suppressDepth--;
        }
    }

    private void ShowHud(string message) => ShowStatus(message, string.Empty, StatusSeverity.Success);

    private void ShowStatus(string title, string message, StatusSeverity severity, bool autoHide = true)
    {
        _statusHideTimer.Stop();
        StatusBanner.Title = title;
        StatusBanner.Message = message;
        StatusBanner.Severity = GetSeverity(severity);
        StatusBanner.IsOpen = true;
        if (autoHide && severity != StatusSeverity.Error)
        {
            _statusHideTimer.Start();
        }
    }

    private void HideStatus() => StatusBanner.IsOpen = false;

    private static InfoBarSeverity GetSeverity(StatusSeverity severity) => severity switch
    {
        StatusSeverity.Success => InfoBarSeverity.Success,
        StatusSeverity.Warning => InfoBarSeverity.Warning,
        StatusSeverity.Error => InfoBarSeverity.Error,
        _ => InfoBarSeverity.Informational,
    };

    private enum StatusSeverity
    {
        Informational,
        Success,
        Warning,
        Error,
    }

    private static int ClampToInt(double value, int minimum, int maximum) =>
        Math.Clamp((int)Math.Round(value), minimum, maximum);

    private static Color ToColor(uint color, byte alpha) =>
        Color.FromArgb(alpha, (byte)(color & 255), (byte)(color >> 8 & 255), (byte)(color >> 16 & 255));

    private static AppSettings WithLaunchAtSignIn(AppSettings current, bool launchAtSignIn) =>
        new()
        {
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            LaunchAtSignIn = launchAtSignIn,
            Appearance = current.ResolveAppearance(),
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            SettingsLanguage = current.SettingsLanguage,
            Groups = current.Groups,
        };

    private static AppSettings WithAppearance(
        AppSettings current,
        GroupTheme? theme = null,
        IconStyle? iconStyle = null,
        GroupCornerStyle? cornerStyle = null,
        int? transparency = null)
    {
        var previous = current.ResolveAppearance();
        return new AppSettings
        {
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            LaunchAtSignIn = current.LaunchAtSignIn,
            Appearance = new GroupAppearanceSettings
            {
                Theme = theme ?? previous.Theme,
                IconStyle = iconStyle ?? previous.IconStyle,
                CornerStyle = cornerStyle ?? previous.CornerStyle,
                BackgroundTransparency = transparency ?? previous.BackgroundTransparency,
            },
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            SettingsLanguage = current.SettingsLanguage,
            Groups = current.Groups,
        };
    }

    private static AppSettings WithGroupSnap(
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
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            LaunchAtSignIn = current.LaunchAtSignIn,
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
            SettingsLanguage = current.SettingsLanguage,
            Groups = current.Groups,
        };
    }

    private static AppSettings WithNewGroup(AppSettings current, int? width = null, int? height = null)
    {
        var previous = current.NewGroup;
        return new AppSettings
        {
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
            LaunchAtSignIn = current.LaunchAtSignIn,
            Appearance = current.ResolveAppearance(),
            GroupSnap = current.GroupSnap,
            NewGroup = new NewGroupSettings
            {
                WidthDip = width ?? previous.WidthDip,
                HeightDip = height ?? previous.HeightDip,
                CornerStyle = previous.CornerStyle,
            },
            SettingsLanguage = current.SettingsLanguage,
            Groups = current.Groups,
        };
    }

    private sealed record SearchSettingEntry(string Title, string Keywords, int PageIndex,
        FrameworkElement Target, Control? FocusTarget = null);

    private sealed class GroupEditorRow
    {
        public GroupEditorRow(TextBox input, TextBlock errorLabel, GroupPreferences initial)
        {
            Input = input;
            ErrorLabel = errorLabel;
            Initial = initial;
        }

        public TextBox Input { get; }
        public TextBlock ErrorLabel { get; }
        public GroupPreferences Initial { get; set; }
    }
}
