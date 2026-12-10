using System.ComponentModel;
using System.Diagnostics;
using System.Numerics;
using System.Security;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace DeskContainer.Settings;

public sealed partial class SettingsWindow : Window
{
    private readonly string _configPath;
    private readonly string _layoutPath;
    private readonly string _startupExecutable;
    private readonly nint _desktopOwner;
    private readonly Dictionary<Guid, GroupEditorRow> _editors = [];
    private readonly UISettings _systemColors = new();
    private readonly DispatcherQueueTimer _transparencySaveTimer;
    private readonly DispatcherQueueTimer _statusHideTimer;
    private readonly SolidColorBrush _previewBorderBrush = new();
    private readonly SolidColorBrush _previewHeaderBrush = new();
    private readonly SolidColorBrush _previewBodyBrush = new();
    private readonly SolidColorBrush _previewTitleBrush = new();
    private AppSettings _currentSettings;
    private GroupTheme _theme;
    private int _suppressDepth;
    private bool _transparencyDirty;
    private bool _dialogOpen;
    private DropShadow? _titleShadow;
    private DropShadow? _itemShadow1;
    private DropShadow? _itemShadow2;
    private DropShadow? _itemShadow3;

    public SettingsWindow(string configPath, string layoutPath, nint desktopOwner)
    {
        _configPath = configPath;
        _layoutPath = layoutPath;
        _startupExecutable = Path.Combine(Path.GetDirectoryName(configPath)!, "DeskContainer.exe");
        _desktopOwner = desktopOwner;
        InitializeComponent();

        ConfigureWindowChrome();
        BackgroundTransparency.Maximum = GroupAppearanceSettings.MaximumBackgroundTransparency;
        ConfigPathText.Text = _configPath;
        ToolTipService.SetToolTip(ConfigPathText, _configPath);

        _transparencySaveTimer = DispatcherQueue.CreateTimer();
        _transparencySaveTimer.Interval = TimeSpan.FromMilliseconds(220);
        _transparencySaveTimer.IsRepeating = false;
        _transparencySaveTimer.Tick += (_, _) => FlushPendingTransparency();

        _statusHideTimer = DispatcherQueue.CreateTimer();
        _statusHideTimer.Interval = TimeSpan.FromMilliseconds(3500);
        _statusHideTimer.IsRepeating = false;
        _statusHideTimer.Tick += (_, _) => StatusBanner.IsOpen = false;

        SizeAndCenterWindow();
        ContentScroll.SizeChanged += OnContentScrollSizeChanged;
        BackgroundTransparency.AddHandler(UIElement.PointerCaptureLostEvent,
            new PointerEventHandler(OnTransparencyPointerCaptureLost), true);
        BackgroundTransparency.LostFocus += (_, _) => FlushPendingTransparency();

        CurrentPreview.BorderBrush = _previewBorderBrush;
        CurrentPreviewHeader.Background = _previewHeaderBrush;
        CurrentPreviewBody.Background = _previewBodyBrush;
        PreviewTitle.Foreground = _previewTitleBrush;

        _currentSettings = AppSettingsStore.LoadOrCreate(Path.GetDirectoryName(_configPath)!, out string? notice);
        Display(_currentSettings);
        Navigation.SelectedItem = AppearanceTab;
        _systemColors.ColorValuesChanged += OnSystemColorsChanged;
        Closed += OnWindowClosed;

        LoadGroups(_currentSettings);
        if (notice is not null)
        {
            ShowStatus("配置读取失败", notice, InfoBarSeverity.Warning, autoHide: false);
        }
    }

    private bool IsSuppressed => _suppressDepth > 0;

    private void ConfigureWindowChrome()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);

        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
            AppWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
            AppWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        }

        if (MicaController.IsSupported())
        {
            SystemBackdrop = new MicaBackdrop { Kind = MicaKind.BaseAlt };
            RootGrid.Background = null;
        }

        string iconPath = Path.Combine(AppContext.BaseDirectory, "DeskContainer.ico");
        if (File.Exists(iconPath))
        {
            AppWindow.SetIcon(iconPath);
            TitleBarIcon.Source = new BitmapImage(new Uri(iconPath));
            TitleBarIcon.Visibility = Visibility.Visible;
        }
    }

    private void SizeAndCenterWindow()
    {
        if (DesktopCoordinates.GetMonitorAtCursor() is not { } monitor)
        {
            AppWindow.Resize(new SizeInt32(900, 650));
            if (AppWindow.Presenter is OverlappedPresenter fallbackPresenter)
            {
                fallbackPresenter.PreferredMinimumWidth = 620;
                fallbackPresenter.PreferredMinimumHeight = 480;
            }
            return;
        }

        var workArea = monitor.WorkArea;
        uint dpi = monitor.Dpi;
        var bounds = new LayoutRect(workArea.Left, workArea.Top, workArea.Width, workArea.Height)
            .CenteredWindow(LayoutScale.ToPixels(900, dpi), LayoutScale.ToPixels(650, dpi), LayoutScale.ToPixels(16, dpi));
        AppWindow.MoveAndResize(new RectInt32(bounds.Left, bounds.Top, bounds.Width, bounds.Height));
        if (AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.PreferredMinimumWidth = LayoutScale.ToPixels(620, dpi);
            presenter.PreferredMinimumHeight = LayoutScale.ToPixels(480, dpi);
        }
    }

    private void OnContentScrollSizeChanged(object sender, SizeChangedEventArgs args)
    {
        var padding = args.NewSize.Width < 560
            ? new Thickness(20, 16, 20, 24)
            : new Thickness(36, 24, 36, 36);
        if (PageContainer.Padding != padding)
        {
            PageContainer.Padding = padding;
        }
    }

    private void OnWindowClosed(object sender, WindowEventArgs args)
    {
        _systemColors.ColorValuesChanged -= OnSystemColorsChanged;
        _transparencySaveTimer.Stop();
        _statusHideTimer.Stop();
        FlushPendingTransparency();
        CommitPendingGroupEdits();
        PostPreview(0);
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        CommitPendingGroupEdits();
        FlushPendingTransparency();

        string? page = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        AppearancePage.Visibility = page == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        LayoutPage.Visibility = page == "layout" ? Visibility.Visible : Visibility.Collapsed;
        GroupsPage.Visibility = page == "groups" ? Visibility.Visible : Visibility.Collapsed;
        GeneralPage.Visibility = page == "general" ? Visibility.Visible : Visibility.Collapsed;

        if (page == "groups")
        {
            LoadGroups(_currentSettings);
        }
        else if (page == "general")
        {
            RefreshStartupRegistration();
        }

        ContentScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void Display(AppSettings settings)
    {
        RunSuppressed(() =>
        {
            LaunchAtSignIn.IsOn = settings.LaunchAtSignIn;
            TakeOverDesktopIcons.IsOn = settings.TakeOverDesktopIcons;
            SnapEnabled.IsOn = settings.GroupSnap.Enabled;
            GlowEnabled.IsOn = settings.GroupSnap.GlowEnabled;
            SnapGap.Value = settings.GroupSnap.GapDip;
            SnapDistance.Value = settings.GroupSnap.SnapDistanceDip;
            ReleaseDistance.Minimum = settings.GroupSnap.SnapDistanceDip;
            ReleaseDistance.Value = settings.GroupSnap.ReleaseDistanceDip;
            GroupWidth.Value = settings.NewGroup.WidthDip;
            GroupHeight.Value = settings.NewGroup.HeightDip;

            var appearance = settings.ResolveAppearance();
            _theme = appearance.Theme;
            ThemeChoice.SelectedIndex = (int)appearance.Theme;
            CornerStyle.SelectedIndex = GroupAppearanceSettings.GetCornerRadiusDip(appearance.CornerStyle) > 0 ? 1 : 0;
            BackgroundTransparency.Value = GroupAppearanceSettings.ClampBackgroundTransparency(appearance.BackgroundTransparency);
        });

        _transparencyDirty = false;
        _transparencySaveTimer.Stop();
        UpdateSnapDependentState();
        UpdateSnapSummary(settings.GroupSnap.GapDip, settings.GroupSnap.SnapDistanceDip, settings.GroupSnap.ReleaseDistanceDip);
        ApplyTheme();
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (IsSuppressed || ThemeChoice.SelectedIndex < 0)
        {
            return;
        }

        var previousTheme = _theme;
        var nextTheme = (GroupTheme)ThemeChoice.SelectedIndex;
        _theme = nextTheme;
        ApplyTheme();

        int transparency = FlushPendingTransparencyValue();
        if (!TryPersist(current => WithAppearance(current, theme: nextTheme, transparency: transparency)))
        {
            _theme = previousTheme;
            RunSuppressed(() => ThemeChoice.SelectedIndex = (int)previousTheme);
            ApplyTheme();
        }
    }

    private void OnCornerStyleChanged(object sender, SelectionChangedEventArgs args)
    {
        if (IsSuppressed || CornerStyle.SelectedIndex < 0)
        {
            return;
        }

        var previousCorner = _currentSettings.ResolveAppearance().CornerStyle;
        var nextCorner = CornerStyle.SelectedIndex == 0 ? GroupCornerStyle.Square : GroupCornerStyle.Small;
        UpdateTransparencyPreview();

        int transparency = FlushPendingTransparencyValue();
        if (!TryPersist(current => WithAppearance(current, cornerStyle: nextCorner, transparency: transparency)))
        {
            RunSuppressed(() => CornerStyle.SelectedIndex = GroupAppearanceSettings.GetCornerRadiusDip(previousCorner) > 0 ? 1 : 0);
            UpdateTransparencyPreview();
        }
    }

    private void OnTransparencyChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        UpdateTransparencyPreview();
        if (IsSuppressed)
        {
            return;
        }

        _transparencyDirty = true;
        PostPreview((nuint)Math.Round(args.NewValue) + 1);
        _transparencySaveTimer.Stop();
        _transparencySaveTimer.Start();
    }

    private void OnTransparencyPointerCaptureLost(object sender, PointerRoutedEventArgs args) =>
        FlushPendingTransparency();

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
        }
    }

    private int FlushPendingTransparencyValue()
    {
        _transparencySaveTimer.Stop();
        _transparencyDirty = false;
        return GroupAppearanceSettings.ClampBackgroundTransparency((int)Math.Round(BackgroundTransparency.Value));
    }

    private void OnPreviewLoaded(object sender, RoutedEventArgs args) => UpdateTransparencyPreview();

    private void ApplyTheme()
    {
        bool light = new GroupAppearanceSettings { Theme = _theme }.IsLight(DesktopAppearance.IsSystemLight);
        RootGrid.RequestedTheme = light ? ElementTheme.Light : ElementTheme.Dark;
        if (AppWindowTitleBar.IsCustomizationSupported())
        {
            AppWindow.TitleBar.PreferredTheme = light ? TitleBarTheme.Light : TitleBarTheme.Dark;
        }
        UpdateTransparencyPreview();
    }

    private void UpdateTransparencyPreview()
    {
        if (CurrentPreview is null)
        {
            return;
        }

        int percent = GroupAppearanceSettings.ClampBackgroundTransparency((int)Math.Round(BackgroundTransparency.Value));
        TransparencyValue.Text = $"{percent}%";

        bool light = RootGrid.RequestedTheme == ElementTheme.Light;
        var palette = GroupPalette.ForTheme(light);
        byte bodyAlpha = (byte)GroupAppearanceSettings.GetBackgroundAlpha(percent);
        byte headerAlpha = (byte)GroupAppearanceSettings.GetTitleBarAlpha(percent);

        int radius = GroupAppearanceSettings.GetCornerRadiusDip(CornerStyle.SelectedIndex == 1 ? GroupCornerStyle.Small : GroupCornerStyle.Square);
        CurrentPreview.CornerRadius = new CornerRadius(radius);
        CurrentPreviewHeader.CornerRadius = new CornerRadius(radius, radius, 0, 0);
        CurrentPreviewBody.CornerRadius = new CornerRadius(0, 0, radius, radius);

        _previewBorderBrush.Color = ToColor(palette.Border, 255);
        _previewHeaderBrush.Color = ToColor(palette.Header, headerAlpha);
        _previewBodyBrush.Color = ToColor(palette.Body, bodyAlpha);
        _previewTitleBrush.Color = ToColor(palette.Text, 255);

        var titleShadowColor = light ? Colors.White : Colors.Black;
        float titleShadowOpacity = (float)GroupAppearanceSettings.GetTextShadowOpacity(percent);
        UpdateTextShadow(PreviewTitle, PreviewTitleShadowHost, ref _titleShadow, titleShadowColor, titleShadowOpacity, Vector3.Zero);

        var itemShadowOffset = new Vector3(1, 1, 0);
        UpdateTextShadow(PreviewItemLabel1, PreviewItemShadowHost1, ref _itemShadow1, Colors.Black, 1, itemShadowOffset);
        UpdateTextShadow(PreviewItemLabel2, PreviewItemShadowHost2, ref _itemShadow2, Colors.Black, 1, itemShadowOffset);
        UpdateTextShadow(PreviewItemLabel3, PreviewItemShadowHost3, ref _itemShadow3, Colors.Black, 1, itemShadowOffset);
    }

    private static void UpdateTextShadow(
        TextBlock label,
        Border host,
        ref DropShadow? shadow,
        global::Windows.UI.Color color,
        float opacity,
        Vector3 offset)
    {
        if (shadow is null && opacity > 0 && label.IsLoaded)
        {
            var compositor = ElementCompositionPreview.GetElementVisual(host).Compositor;
            var visual = compositor.CreateSpriteVisual();
            visual.RelativeSizeAdjustment = Vector2.One;
            shadow = compositor.CreateDropShadow();
            shadow.Mask = label.GetAlphaMask();
            shadow.BlurRadius = GroupAppearanceSettings.TextShadowRadiusDip;
            visual.Shadow = shadow;
            ElementCompositionPreview.SetElementChildVisual(host, visual);
        }

        if (shadow is null)
        {
            return;
        }

        shadow.Color = color;
        shadow.Opacity = opacity;
        shadow.Offset = offset;
    }

    private void OnSnapEnabledToggled(object sender, RoutedEventArgs args)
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

    private void OnGlowEnabledToggled(object sender, RoutedEventArgs args)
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
        GlowEnabled.IsEnabled = enabled;
        GlowCard.Opacity = enabled ? 1.0 : 0.55;
        SnapAdvancedExpander.IsEnabled = enabled;
        if (!enabled)
        {
            SnapAdvancedExpander.IsExpanded = false;
        }
    }

    private void OnSnapNumberChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        if (!double.IsFinite(SnapGap.Value) || !double.IsFinite(SnapDistance.Value) || !double.IsFinite(ReleaseDistance.Value))
        {
            return;
        }

        int gap = ClampToInt(SnapGap.Value, 0, 10_000);
        int snapDistance = ClampToInt(SnapDistance.Value, 0, 10_000);
        int releaseDistance = ClampToInt(ReleaseDistance.Value, snapDistance, 10_000);

        RunSuppressed(() =>
        {
            ReleaseDistance.Minimum = snapDistance;
            if (SnapGap.Value != gap) SnapGap.Value = gap;
            if (SnapDistance.Value != snapDistance) SnapDistance.Value = snapDistance;
            if (ReleaseDistance.Value != releaseDistance) ReleaseDistance.Value = releaseDistance;
        });

        UpdateSnapSummary(gap, snapDistance, releaseDistance);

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

    private void OnNewGroupSizeChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (IsSuppressed || !double.IsFinite(GroupWidth.Value) || !double.IsFinite(GroupHeight.Value))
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

    private void OnNumberBoxLostFocus(object sender, RoutedEventArgs args)
    {
        if (sender is not NumberBox box || double.IsFinite(box.Value))
        {
            return;
        }

        RunSuppressed(() =>
        {
            if (ReferenceEquals(box, SnapGap)) box.Value = _currentSettings.GroupSnap.GapDip;
            else if (ReferenceEquals(box, SnapDistance)) box.Value = _currentSettings.GroupSnap.SnapDistanceDip;
            else if (ReferenceEquals(box, ReleaseDistance)) box.Value = _currentSettings.GroupSnap.ReleaseDistanceDip;
            else if (ReferenceEquals(box, GroupWidth)) box.Value = _currentSettings.NewGroup.WidthDip;
            else if (ReferenceEquals(box, GroupHeight)) box.Value = _currentSettings.NewGroup.HeightDip;
        });
    }

    private void RestoreSnapNumbers(GroupSnapSettings snap)
    {
        RunSuppressed(() =>
        {
            SnapGap.Value = snap.GapDip;
            SnapDistance.Value = snap.SnapDistanceDip;
            ReleaseDistance.Minimum = snap.SnapDistanceDip;
            ReleaseDistance.Value = snap.ReleaseDistanceDip;
        });
        UpdateSnapSummary(snap.GapDip, snap.SnapDistanceDip, snap.ReleaseDistanceDip);
    }

    private void UpdateSnapSummary(int gap, int snapDistance, int releaseDistance) =>
        SnapSummaryText.Text = $"间距 {gap} px · 吸附 {snapDistance} px · 脱离 {releaseDistance} px";

    private void OnLaunchAtSignInToggled(object sender, RoutedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        bool enabled = LaunchAtSignIn.IsOn;
        try
        {
            if (!TryPersist(current => WithLaunchAtSignIn(current, enabled),
                    (_, updated) => SignInStartup.Apply(_startupExecutable, updated.LaunchAtSignIn)))
            {
                RunSuppressed(() => LaunchAtSignIn.IsOn = !enabled);
            }
        }
        finally
        {
            RefreshStartupRegistration();
        }
    }

    private void OnTakeOverDesktopIconsToggled(object sender, RoutedEventArgs args)
    {
        if (IsSuppressed) return;
        bool enabled = TakeOverDesktopIcons.IsOn;
        if (!TryPersist(current => current.WithDesktopTakeover(enabled)))
            RunSuppressed(() => TakeOverDesktopIcons.IsOn = !enabled);
    }

    private void RefreshStartupRegistration()
    {
        try
        {
            var registration = SignInStartup.Read(_startupExecutable);
            switch (registration)
            {
                case StartupRegistration.CurrentExecutable:
                    StartupDescription.Text = "已通过 Windows 任务计划程序注册当前便携目录";
                    HideStartupStatusBar();
                    break;
                case StartupRegistration.Missing:
                    StartupDescription.Text = "登录系统后自动启动 DeskContainer";
                    HideStartupStatusBar();
                    break;
                case StartupRegistration.LegacyRegistration:
                    StartupDescription.Text = "登录系统后自动启动 DeskContainer";
                    ShowStartupActionBar(
                        InfoBarSeverity.Informational,
                        "检测到旧版注册表启动项",
                        "建议迁移到 Windows 任务计划程序，确保便携目录移动后仍可正常管理。",
                        "迁移到任务计划");
                    break;
                case StartupRegistration.OtherExecutable:
                    StartupDescription.Text = "登录系统后自动启动 DeskContainer";
                    ShowStartupActionBar(
                        InfoBarSeverity.Warning,
                        "登录启动项指向其他位置",
                        "当前系统注册的启动路径不是此便携目录。",
                        "切换到当前目录");
                    break;
                case StartupRegistration.NeedsRepair:
                    StartupDescription.Text = "登录系统后自动启动 DeskContainer";
                    ShowStartupActionBar(
                        InfoBarSeverity.Warning,
                        "登录任务需要修复",
                        "检测到开机启动任务已停用或配置与当前目录不一致。",
                        "立即修复");
                    break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            StartupDescription.Text = "登录系统后自动启动 DeskContainer";
            StartupStatusBar.Severity = InfoBarSeverity.Error;
            StartupStatusBar.Title = "无法查询 Windows 登录任务";
            StartupStatusBar.Message = exception.Message;
            StartupStatusBar.ActionButton = null;
            StartupStatusBar.Visibility = Visibility.Visible;
            StartupStatusBar.IsOpen = true;
        }
    }

    private void HideStartupStatusBar()
    {
        StartupStatusBar.IsOpen = false;
        StartupStatusBar.Visibility = Visibility.Collapsed;
        StartupStatusBar.ActionButton = null;
    }

    private void ShowStartupActionBar(InfoBarSeverity severity, string title, string message, string actionText)
    {
        var actionButton = new Button { Content = actionText };
        actionButton.Click += (_, _) => RepairStartupRegistration();

        StartupStatusBar.Severity = severity;
        StartupStatusBar.Title = title;
        StartupStatusBar.Message = message;
        StartupStatusBar.ActionButton = actionButton;
        StartupStatusBar.Visibility = Visibility.Visible;
        StartupStatusBar.IsOpen = true;
    }

    private void RepairStartupRegistration()
    {
        if (TryPersist(current => WithLaunchAtSignIn(current, true),
                (_, _) => SignInStartup.Apply(_startupExecutable, true)))
        {
            RunSuppressed(() => LaunchAtSignIn.IsOn = true);
            ShowStatus("已更新开机启动项", "已配置为从当前便携目录登录启动。", InfoBarSeverity.Success);
        }
        RefreshStartupRegistration();
    }

    private void OnOpenConfigFolder(object sender, RoutedEventArgs args)
    {
        try
        {
            if (File.Exists(_configPath))
            {
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    Arguments = $"/select,\"{_configPath}\"",
                });
            }
            else
            {
                string directory = Path.GetDirectoryName(_configPath) ?? AppContext.BaseDirectory;
                Process.Start(new ProcessStartInfo("explorer.exe")
                {
                    Arguments = $"\"{directory}\"",
                });
            }
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            ShowStatus("无法打开目录", exception.Message, InfoBarSeverity.Error, autoHide: false);
        }
    }

    private async void OnResetRequested(object sender, RoutedEventArgs args)
    {
        if (_dialogOpen || RootGrid.XamlRoot is null)
        {
            return;
        }

        _dialogOpen = true;
        try
        {
            var dialog = new ContentDialog
            {
                XamlRoot = RootGrid.XamlRoot,
                RequestedTheme = RootGrid.RequestedTheme,
                Title = "恢复默认设置？",
                Content = "这会将外观、布局与吸附、新建分组尺寸和开机启动恢复为默认设置。现有的桌面分组和文件不会被更改。",
                PrimaryButtonText = "恢复默认",
                CloseButtonText = "取消",
                DefaultButton = ContentDialogButton.Close,
            };

            if (await dialog.ShowAsync() != ContentDialogResult.Primary)
            {
                return;
            }

            FlushPendingTransparency();
            if (TryPersist(
                    current => new AppSettings { TakeOverDesktopIcons = current.TakeOverDesktopIcons, Groups = new Dictionary<Guid, GroupPreferences>(current.Groups) },
                    (current, updated) => current.LaunchAtSignIn != updated.LaunchAtSignIn
                        ? SignInStartup.Apply(_startupExecutable, updated.LaunchAtSignIn)
                        : null))
            {
                Display(_currentSettings);
                RefreshStartupRegistration();
                ShowStatus("已恢复默认设置", "", InfoBarSeverity.Success);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private void OnRefreshGroups(object sender, RoutedEventArgs args)
    {
        CommitPendingGroupEdits();
        LoadGroups(_currentSettings);
    }

    private void LoadGroups(AppSettings settings)
    {
        try
        {
            var groups = AppSettingsStore.ReadGroups(_layoutPath);
            _editors.Clear();
            GroupEditors.Children.Clear();
            GroupsCountHeader.Text = groups.Count > 0 ? $"桌面分组（{groups.Count}）" : "桌面分组";

            if (groups.Count == 0)
            {
                GroupEditors.Children.Add(CreateEmptyGroupsCard());
                return;
            }

            for (int index = 0; index < groups.Count; index++)
            {
                var group = groups[index];
                settings.Groups.TryGetValue(group.Id, out var preferences);
                var original = preferences ?? new GroupPreferences(group.Title);
                var card = CreateGroupEditorCard(group.Id, original, index + 1, out var row);
                GroupEditors.Children.Add(card);
                _editors.Add(group.Id, row);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowStatus("无法读取分组", error.Message, InfoBarSeverity.Warning, autoHide: false);
        }
    }

    private Border CreateEmptyGroupsCard()
    {
        var icon = new FontIcon
        {
            Glyph = "\uE8F1",
            Style = (Style)RootGrid.Resources["SettingsEmptyIconStyle"],
        };
        var title = new TextBlock
        {
            Text = "当前桌面上还没有分组",
            Style = (Style)RootGrid.Resources["SettingsCardTitleStyle"],
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var description = new TextBlock
        {
            Text = "右键点击系统托盘中的 DeskContainer 图标，选择“创建分组”即可开始整理桌面。",
            Style = (Style)RootGrid.Resources["SettingsCardDescriptionStyle"],
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };

        return new Border
        {
            Style = (Style)RootGrid.Resources["SettingsCardStyle"],
            Padding = new Thickness(24, 28, 24, 28),
            Child = new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { icon, title, description },
            },
        };
    }

    private Border CreateGroupEditorCard(Guid groupId, GroupPreferences original, int displayIndex, out GroupEditorRow row)
    {
        var icon = new FontIcon
        {
            Glyph = "\uE8B7",
            Style = (Style)RootGrid.Resources["SettingsCardIconStyle"],
        };

        var input = new TextBox
        {
            Text = original.Title,
            MaxLength = GroupTitleDialog.MaximumLength,
            PlaceholderText = "输入分组名称",
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };

        var errorLabel = new TextBlock
        {
            Text = "分组名称不能为空，按 Esc 可恢复原名称",
            Style = (Style)RootGrid.Resources["SettingsInlineErrorStyle"],
            Visibility = Visibility.Collapsed,
        };

        var editorStack = new StackPanel
        {
            Spacing = 4,
            Children = { input, errorLabel },
        };

        var indexBadge = new TextBlock
        {
            Text = $"#{displayIndex}",
            Style = (Style)RootGrid.Resources["SettingsCardDescriptionStyle"],
            VerticalAlignment = VerticalAlignment.Center,
        };
        Typography.SetNumeralAlignment(indexBadge, FontNumeralAlignment.Tabular);

        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(editorStack, 1);
        Grid.SetColumn(indexBadge, 2);
        grid.Children.Add(icon);
        grid.Children.Add(editorStack);
        grid.Children.Add(indexBadge);

        var editorRow = new GroupEditorRow(input, errorLabel, original);
        row = editorRow;

        input.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(input.Text))
            {
                editorRow.ErrorLabel.Visibility = Visibility.Collapsed;
            }
        };

        input.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter)
            {
                e.Handled = true;
                CommitGroupEditor(groupId, editorRow, showSavedFeedback: true);
            }
            else if (e.Key == global::Windows.System.VirtualKey.Escape)
            {
                e.Handled = true;
                editorRow.Input.Text = editorRow.Initial.Title;
                editorRow.ErrorLabel.Visibility = Visibility.Collapsed;
            }
        };

        input.LostFocus += (_, _) => CommitGroupEditor(groupId, editorRow, showSavedFeedback: false);

        return new Border
        {
            Style = (Style)RootGrid.Resources["SettingsCardStyle"],
            Child = grid,
        };
    }

    private void CommitPendingGroupEdits()
    {
        foreach (var (id, row) in _editors)
        {
            CommitGroupEditor(id, row, showSavedFeedback: false);
        }
    }

    private void CommitGroupEditor(Guid groupId, GroupEditorRow row, bool showSavedFeedback)
    {
        string trimmed = row.Input.Text.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            row.ErrorLabel.Visibility = Visibility.Visible;
            return;
        }

        row.ErrorLabel.Visibility = Visibility.Collapsed;
        if (trimmed == row.Initial.Title)
        {
            if (row.Input.Text != trimmed)
            {
                row.Input.Text = trimmed;
            }
            return;
        }

        var updatedPreferences = row.Initial with { Title = trimmed };
        if (TryPersist(current => current.WithGroupTitle(groupId, trimmed)))
        {
            row.Initial = updatedPreferences;
            row.Input.Text = trimmed;
            if (showSavedFeedback)
            {
                ShowStatus("已重命名分组", $"“{trimmed}”已保存。", InfoBarSeverity.Success);
            }
        }
        else
        {
            row.Input.Text = row.Initial.Title;
        }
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
            ShowStatus("无法保存设置", exception.Message, InfoBarSeverity.Error, autoHide: false);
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

    private void OnSystemColorsChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() =>
        {
            if (_theme == GroupTheme.System)
            {
                ApplyTheme();
            }
        });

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

    private void ShowStatus(string title, string message, InfoBarSeverity severity, bool autoHide = true)
    {
        _statusHideTimer.Stop();
        StatusBanner.Title = title;
        StatusBanner.Message = message;
        StatusBanner.Severity = severity;
        StatusBanner.IsOpen = true;
        if (autoHide && severity != InfoBarSeverity.Error)
        {
            _statusHideTimer.Start();
        }
    }

    private static int ClampToInt(double value, int minimum, int maximum) =>
        Math.Clamp((int)Math.Round(value), minimum, maximum);

    private static global::Windows.UI.Color ToColor(uint color, byte alpha) =>
        global::Windows.UI.Color.FromArgb(alpha, (byte)(color & 255), (byte)(color >> 8 & 255), (byte)(color >> 16 & 255));

    private static AppSettings WithLaunchAtSignIn(AppSettings current, bool launchAtSignIn) =>
        new()
        {
            TakeOverDesktopIcons = current.TakeOverDesktopIcons,
            LaunchAtSignIn = launchAtSignIn,
            Appearance = current.ResolveAppearance(),
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        };

    private static AppSettings WithAppearance(
        AppSettings current,
        GroupTheme? theme = null,
        GroupCornerStyle? cornerStyle = null,
        int? transparency = null)
    {
        var previous = current.ResolveAppearance();
        return new AppSettings
        {
            TakeOverDesktopIcons = current.TakeOverDesktopIcons,
            LaunchAtSignIn = current.LaunchAtSignIn,
            Appearance = new GroupAppearanceSettings
            {
                Theme = theme ?? previous.Theme,
                CornerStyle = cornerStyle ?? previous.CornerStyle,
                BackgroundTransparency = transparency ?? previous.BackgroundTransparency,
            },
            GroupSnap = current.GroupSnap,
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        };
    }

    private static AppSettings WithGroupSnap(
        AppSettings current,
        bool? enabled = null,
        bool? glowEnabled = null,
        int? gap = null,
        int? snapDistance = null,
        int? releaseDistance = null)
    {
        var previous = current.GroupSnap;
        return new AppSettings
        {
            TakeOverDesktopIcons = current.TakeOverDesktopIcons,
            LaunchAtSignIn = current.LaunchAtSignIn,
            Appearance = current.ResolveAppearance(),
            GroupSnap = new GroupSnapSettings
            {
                Enabled = enabled ?? previous.Enabled,
                GlowEnabled = glowEnabled ?? previous.GlowEnabled,
                GapDip = gap ?? previous.GapDip,
                SnapDistanceDip = snapDistance ?? previous.SnapDistanceDip,
                ReleaseDistanceDip = releaseDistance ?? previous.ReleaseDistanceDip,
            },
            NewGroup = current.NewGroup,
            Groups = current.Groups,
        };
    }

    private static AppSettings WithNewGroup(AppSettings current, int? width = null, int? height = null)
    {
        var previous = current.NewGroup;
        return new AppSettings
        {
            TakeOverDesktopIcons = current.TakeOverDesktopIcons,
            LaunchAtSignIn = current.LaunchAtSignIn,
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
