using System.ComponentModel;
using System.Diagnostics;
using System.Security;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.Settings;

public sealed partial class SettingsWindow : Window
{
    private readonly string _configPath;
    private readonly string _layoutPath;
    private readonly string _startupExecutable;
    private readonly nint _desktopOwner;
    private readonly Dictionary<Guid, GroupEditorRow> _editors = [];
    private readonly DispatcherTimer _transparencySaveTimer;
    private readonly DispatcherTimer _statusHideTimer;
    private readonly SolidColorBrush _previewBorderBrush = new();
    private readonly SolidColorBrush _previewHeaderBrush = new();
    private readonly SolidColorBrush _previewBodyBrush = new();
    private readonly SolidColorBrush _previewTitleBrush = new();
    private AppSettings _currentSettings;
    private GroupTheme _theme;
    private int _suppressDepth;
    private bool _transparencyDirty;
    private bool _dialogOpen;

    public SettingsWindow(string configPath, string layoutPath, nint desktopOwner)
    {
        _configPath = configPath;
        _layoutPath = layoutPath;
        _startupExecutable = Path.Combine(Path.GetDirectoryName(configPath)!, "DeskContainer.exe");
        _desktopOwner = desktopOwner;
        RunSuppressed(() => InitializeComponent());

        Icon = new WindowIcon(Path.Combine(AppContext.BaseDirectory, "DeskContainer.ico"));
        BackgroundTransparency.Maximum = GroupAppearanceSettings.MaximumBackgroundTransparency;
        ConfigPathText.Text = _configPath;
        ToolTip.SetTip(ConfigPathText, _configPath);

        _transparencySaveTimer = new DispatcherTimer();
        _transparencySaveTimer.Interval = TimeSpan.FromMilliseconds(220);
        _transparencySaveTimer.Tick += (_, _) => FlushPendingTransparency();

        _statusHideTimer = new DispatcherTimer();
        _statusHideTimer.Interval = TimeSpan.FromMilliseconds(3500);
        _statusHideTimer.Tick += (_, _) => HideStatus();

        SizeAndCenterWindow();
        SizeChanged += OnWindowSizeChanged;
        UpdateLayoutDensity(Width);
        BackgroundTransparency.PointerCaptureLost += (_, _) => FlushPendingTransparency();
        BackgroundTransparency.LostFocus += (_, _) => FlushPendingTransparency();

        CurrentPreview.BorderBrush = _previewBorderBrush;
        CurrentPreviewHeader.Background = _previewHeaderBrush;
        CurrentPreviewBody.Background = _previewBodyBrush;
        PreviewTitle.Foreground = _previewTitleBrush;

        _currentSettings = AppSettingsStore.LoadOrCreate(Path.GetDirectoryName(_configPath)!, out string? notice);
        Display(_currentSettings);
        Navigation.SelectedIndex = 0;
        ActualThemeVariantChanged += (_, _) => UpdateTransparencyPreview();
        Closed += OnWindowClosed;

        if (notice is not null)
        {
            ShowStatus("配置读取失败", notice, StatusSeverity.Warning, autoHide: false);
        }
    }

    private bool IsSuppressed => _suppressDepth > 0;

    private void SizeAndCenterWindow()
    {
        if (DesktopCoordinates.GetMonitorAtCursor() is not { } monitor)
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            return;
        }

        var workArea = monitor.WorkArea;
        uint dpi = monitor.Dpi;
        var bounds = new LayoutRect(workArea.Left, workArea.Top, workArea.Width, workArea.Height)
            .CenteredWindow(LayoutScale.ToPixels((int)Width, dpi), LayoutScale.ToPixels((int)Height, dpi), LayoutScale.ToPixels(16, dpi));
        Width = bounds.Width * 96.0 / dpi;
        Height = bounds.Height * 96.0 / dpi;
        Position = new PixelPoint(bounds.Left, bounds.Top);
    }

    private void OnWindowSizeChanged(object? sender, SizeChangedEventArgs args) => UpdateLayoutDensity(args.NewSize.Width);

    private void UpdateLayoutDensity(double width)
    {
        bool compact = width < 780;
        Classes.Set("compact", compact);
        PageContainer.Padding = compact ? new Thickness(22, 20, 22, 26) : new Thickness(36, 28, 36, 36);
    }

    private void OnWindowClosed(object? sender, EventArgs args)
    {
        _transparencySaveTimer.Stop();
        _statusHideTimer.Stop();
        FlushPendingTransparency();
        CommitPendingGroupEdits();
        PostPreview(0);
    }

    private void OnNavigationChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (IsSuppressed || !ReferenceEquals(args.Source, Navigation))
        {
            return;
        }

        CommitPendingGroupEdits();
        FlushPendingTransparency();

        int page = Navigation.SelectedIndex;
        AppearancePage.IsVisible = page == 0;
        LayoutPage.IsVisible = page == 1;
        GroupsPage.IsVisible = page == 2;
        GeneralPage.IsVisible = page == 3;

        if (page == 2)
        {
            LoadGroups(_currentSettings);
        }
        else if (page == 3)
        {
            RefreshStartupRegistration();
        }

        ContentScroll.Offset = default;
    }

    private void Display(AppSettings settings)
    {
        RunSuppressed(() =>
        {
            LaunchAtSignIn.IsChecked = settings.LaunchAtSignIn;
            SnapEnabled.IsChecked = settings.GroupSnap.Enabled;
            GlowEnabled.IsChecked = settings.GroupSnap.GlowEnabled;
            PopulateCollapseSettings(settings);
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

    private void OnThemeChanged(object? sender, SelectionChangedEventArgs args)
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

    private void OnCornerStyleChanged(object? sender, SelectionChangedEventArgs args)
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

    private void OnTransparencyChanged(object? sender, RangeBaseValueChangedEventArgs args)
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
        RequestedThemeVariant = _theme switch
        {
            GroupTheme.Light => ThemeVariant.Light,
            GroupTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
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

        bool light = ActualThemeVariant == ThemeVariant.Light;
        var palette = GroupPalette.ForTheme(light);
        byte bodyAlpha = (byte)GroupAppearanceSettings.GetBackgroundAlpha(percent);
        byte headerAlpha = (byte)GroupAppearanceSettings.GetTitleBarAlpha(percent);
        Classes.Set("previewLightText", !light || bodyAlpha < 160);

        int radius = GroupAppearanceSettings.GetCornerRadiusDip(CornerStyle.SelectedIndex == 1 ? GroupCornerStyle.Small : GroupCornerStyle.Square);
        CurrentPreview.CornerRadius = new CornerRadius(radius);
        CurrentPreviewHeader.CornerRadius = new CornerRadius(radius, radius, 0, 0);
        CurrentPreviewBody.CornerRadius = new CornerRadius(0, 0, radius, radius);

        _previewBorderBrush.Color = ToColor(palette.Border, 255);
        _previewHeaderBrush.Color = ToColor(palette.Header, headerAlpha);
        _previewBodyBrush.Color = ToColor(palette.Body, bodyAlpha);
        _previewTitleBrush.Color = ToColor(palette.Text, 255);

    }

    private void OnSnapEnabledToggled(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        bool enabled = SnapEnabled.IsChecked == true;
        UpdateSnapDependentState();
        if (!TryPersist(current => WithGroupSnap(current, enabled: enabled)))
        {
            RunSuppressed(() => SnapEnabled.IsChecked = !enabled);
            UpdateSnapDependentState();
        }
    }

    private void OnGlowEnabledToggled(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        bool enabled = GlowEnabled.IsChecked == true;
        if (!TryPersist(current => WithGroupSnap(current, glowEnabled: enabled)))
        {
            RunSuppressed(() => GlowEnabled.IsChecked = !enabled);
        }
    }

    private void UpdateSnapDependentState()
    {
        bool enabled = SnapEnabled.IsChecked == true;
        GlowEnabled.IsEnabled = enabled;
        GlowCard.Opacity = enabled ? 1.0 : 0.55;
        SnapAdvancedExpander.IsEnabled = enabled;
        if (!enabled)
        {
            SnapAdvancedExpander.IsExpanded = false;
        }
    }

    private void OnSnapNumberChanged(object? sender, NumericUpDownValueChangedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        if (SnapGap.Value is not { } gapValue || SnapDistance.Value is not { } snapValue || ReleaseDistance.Value is not { } releaseValue)
        {
            return;
        }

        int gap = ClampToInt(gapValue, 0, 10_000);
        int snapDistance = ClampToInt(snapValue, 0, 10_000);
        int releaseDistance = ClampToInt(releaseValue, snapDistance, 10_000);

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

    private void PopulateCollapseSettings(AppSettings settings)
    {
        CollapseEnabled.IsChecked = settings.EnableCollapse;
        CollapseSpeed.IsEnabled = settings.EnableCollapse;
        CollapseSpeed.SelectedIndex = (int)settings.CollapseAnimationSpeed;
    }

    private void OnCollapseEnabledChanged(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed || CollapseEnabled.IsChecked == _currentSettings.EnableCollapse) return;
        bool enabled = CollapseEnabled.IsChecked == true;
        TryPersist(current => WithCollapse(current, enabled, current.CollapseAnimationSpeed));
        RunSuppressed(() => PopulateCollapseSettings(_currentSettings));
    }

    private void OnCollapseSpeedChanged(object? sender, SelectionChangedEventArgs args)
    {
        if (IsSuppressed || CollapseSpeed.SelectedIndex < 0) return;
        var speed = (CollapseAnimationSpeed)CollapseSpeed.SelectedIndex;
        if (speed == _currentSettings.CollapseAnimationSpeed) return;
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
            Groups = current.Groups,
        };

    private void OnNewGroupSizeChanged(object? sender, NumericUpDownValueChangedEventArgs args)
    {
        if (IsSuppressed || GroupWidth.Value is not { } widthValue || GroupHeight.Value is not { } heightValue)
        {
            return;
        }

        int width = ClampToInt(widthValue, 140, 10_000);
        int height = ClampToInt(heightValue, 100, 10_000);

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

    private void OnNumericUpDownLostFocus(object? sender, RoutedEventArgs args)
    {
        if (sender is not NumericUpDown { Value: null } box)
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

    private void OnLaunchAtSignInToggled(object? sender, RoutedEventArgs args)
    {
        if (IsSuppressed)
        {
            return;
        }

        bool enabled = LaunchAtSignIn.IsChecked == true;
        try
        {
            if (!TryPersist(current => WithLaunchAtSignIn(current, enabled),
                    (_, updated) => SignInStartup.Apply(_startupExecutable, updated.LaunchAtSignIn)))
            {
                RunSuppressed(() => LaunchAtSignIn.IsChecked = !enabled);
            }
        }
        finally
        {
            RefreshStartupRegistration();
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
                        StatusSeverity.Informational,
                        "检测到旧版注册表启动项",
                        "建议迁移到 Windows 任务计划程序，确保便携目录移动后仍可正常管理。",
                        "迁移到任务计划");
                    break;
                case StartupRegistration.OtherExecutable:
                    StartupDescription.Text = "登录系统后自动启动 DeskContainer";
                    ShowStartupActionBar(
                        StatusSeverity.Warning,
                        "登录启动项指向其他位置",
                        "当前系统注册的启动路径不是此便携目录。",
                        "切换到当前目录");
                    break;
                case StartupRegistration.NeedsRepair:
                    StartupDescription.Text = "登录系统后自动启动 DeskContainer";
                    ShowStartupActionBar(
                        StatusSeverity.Warning,
                        "登录任务需要修复",
                        "检测到开机启动任务已停用或配置与当前目录不一致。",
                        "立即修复");
                    break;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            StartupDescription.Text = "登录系统后自动启动 DeskContainer";
            ShowStartupActionBar(StatusSeverity.Error, "无法查询 Windows 登录任务", exception.Message);
        }
    }

    private void HideStartupStatusBar() => StartupStatusBar.IsVisible = false;

    private void ShowStartupActionBar(StatusSeverity severity, string title, string message, string? actionText = null)
    {
        StartupStatusTitle.Text = title;
        StartupStatusTitle.Classes.Set("error", severity == StatusSeverity.Error);
        StartupStatusMessage.Text = message;
        StartupAction.Content = actionText;
        StartupAction.IsVisible = actionText is not null;
        StartupStatusBar.IsVisible = true;
    }

    private void OnRepairStartupRegistration(object? sender, RoutedEventArgs args) => RepairStartupRegistration();

    private void RepairStartupRegistration()
    {
        if (TryPersist(current => WithLaunchAtSignIn(current, true),
                (_, _) => SignInStartup.Apply(_startupExecutable, true)))
        {
            RunSuppressed(() => LaunchAtSignIn.IsChecked = true);
            ShowStatus("已更新开机启动项", "已配置为从当前便携目录登录启动。", StatusSeverity.Success);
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
            ShowStatus("无法打开目录", exception.Message, StatusSeverity.Error, autoHide: false);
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
            if (TryPersist(
                    current => new AppSettings { Groups = new Dictionary<Guid, GroupPreferences>(current.Groups) },
                    (current, updated) => current.LaunchAtSignIn != updated.LaunchAtSignIn
                        ? SignInStartup.Apply(_startupExecutable, updated.LaunchAtSignIn)
                        : null))
            {
                Display(_currentSettings);
                RefreshStartupRegistration();
                ShowStatus("已恢复默认设置", "", StatusSeverity.Success);
            }
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private Task<bool> ConfirmResetAsync()
    {
        var confirm = new Button { Content = "恢复默认" };
        var cancel = new Button { Content = "取消", IsDefault = true, IsCancel = true };
        var dialog = new Window
        {
            Title = "恢复默认设置？",
            Width = 400,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            RequestedThemeVariant = ActualThemeVariant,
            Content = new StackPanel
            {
                Margin = new Thickness(24),
                Spacing = 20,
                Children =
                {
                    new TextBlock
                    {
                        Text = "这会将外观、布局与吸附、新建分组尺寸和开机启动恢复为默认设置。现有的桌面分组和文件不会被更改。",
                        TextWrapping = TextWrapping.Wrap,
                    },
                    new StackPanel
                    {
                        Orientation = Orientation.Horizontal,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Spacing = 8,
                        Children = { cancel, confirm },
                    },
                },
            },
        };
        confirm.Click += (_, _) => dialog.Close(true);
        cancel.Click += (_, _) => dialog.Close(false);
        dialog.Opened += (_, _) => cancel.Focus();
        return dialog.ShowDialog<bool>(this);
    }

    private void OnRefreshGroups(object? sender, RoutedEventArgs args)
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

            foreach (var group in groups)
            {
                settings.Groups.TryGetValue(group.Id, out var preferences);
                var original = preferences ?? new GroupPreferences(group.Title);
                var card = CreateGroupEditorCard(group.Id, original, out var row);
                GroupEditors.Children.Add(card);
                _editors.Add(group.Id, row);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowStatus("无法读取分组", error.Message, StatusSeverity.Warning, autoHide: false);
        }
    }

    private Border CreateEmptyGroupsCard()
    {
        var icon = new TextBlock
        {
            Text = "\uE8F1",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            HorizontalAlignment = HorizontalAlignment.Center,
            Classes = { "icon" },
        };
        var title = new TextBlock
        {
            Text = "当前桌面上还没有分组",
            Classes = { "cardTitle" },
            FontWeight = FontWeight.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        var description = new TextBlock
        {
            Text = "右键点击系统托盘中的 DeskContainer 图标，选择“创建分组”即可开始整理桌面。",
            Classes = { "secondary" },
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
        };

        return new Border
        {
            Classes = { "card" },
            Padding = new Thickness(24, 28, 24, 28),
            Child = new StackPanel
            {
                Spacing = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Children = { icon, title, description },
            },
        };
    }

    private Border CreateGroupEditorCard(Guid groupId, GroupPreferences original, out GroupEditorRow row)
    {
        var icon = new TextBlock
        {
            Text = "\uE8B7",
            FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Classes = { "icon" },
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
            Classes = { "error" },
            IsVisible = false,
        };

        var editorStack = new StackPanel
        {
            Spacing = 4,
            Children = { input, errorLabel },
        };

        var grid = new Grid { ColumnSpacing = 16 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        Grid.SetColumn(icon, 0);
        Grid.SetColumn(editorStack, 1);
        grid.Children.Add(icon);
        grid.Children.Add(editorStack);

        var editorRow = new GroupEditorRow(input, errorLabel, original);
        row = editorRow;

        input.TextChanged += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(input.Text))
            {
                editorRow.ErrorLabel.IsVisible = false;
            }
        };

        input.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                e.Handled = true;
                CommitGroupEditor(groupId, editorRow, showSavedFeedback: true);
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                editorRow.Input.Text = editorRow.Initial.Title;
                editorRow.ErrorLabel.IsVisible = false;
            }
        };

        input.LostFocus += (_, _) => CommitGroupEditor(groupId, editorRow, showSavedFeedback: false);

        return new Border
        {
            Classes = { "card" },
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
        string? trimmed = row.Input.Text?.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            row.ErrorLabel.IsVisible = true;
            return;
        }

        row.ErrorLabel.IsVisible = false;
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
                ShowStatus("已重命名分组", $"“{trimmed}”已保存。", StatusSeverity.Success);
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
            ShowStatus("无法保存设置", exception.Message, StatusSeverity.Error, autoHide: false);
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

    private void ShowStatus(string title, string message, StatusSeverity severity, bool autoHide = true)
    {
        _statusHideTimer.Stop();
        StatusTitle.Text = title;
        StatusTitle.Classes.Set("error", severity == StatusSeverity.Error);
        StatusMessage.Text = message;
        StatusMessage.IsVisible = message.Length > 0;
        StatusBanner.IsVisible = true;
        if (autoHide && severity != StatusSeverity.Error)
        {
            _statusHideTimer.Start();
        }
    }

    private void OnDismissStatus(object? sender, RoutedEventArgs args) => HideStatus();

    private void HideStatus()
    {
        _statusHideTimer.Stop();
        StatusBanner.IsVisible = false;
    }

    private enum StatusSeverity
    {
        Informational,
        Success,
        Warning,
        Error,
    }

    private static int ClampToInt(decimal value, int minimum, int maximum) =>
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
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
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
            EnableCollapse = current.EnableCollapse,
            CollapseAnimationSpeed = current.CollapseAnimationSpeed,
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
