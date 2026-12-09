using System.Numerics;
using DeskContainer.Core;
using DeskContainer.Windows;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace DeskContainer.Settings;

public sealed partial class SettingsWindow : Window
{
    private readonly string _configPath;
    private readonly string _layoutPath;
    private readonly nint _desktopOwner;
    private readonly Dictionary<Guid, (TextBox Name, GroupPreferences Initial)> _editors = [];
    private readonly UISettings _systemColors = new();
    private GroupTheme _theme;
    private bool _previewReady;
    private DropShadow? _titleShadow, _opaqueFileShadow, _fileShadow;

    public SettingsWindow(string configPath, string layoutPath, nint desktopOwner)
    {
        _configPath = configPath;
        _layoutPath = layoutPath;
        _desktopOwner = desktopOwner;
        InitializeComponent();
        BackgroundTransparency.Maximum = GroupAppearanceSettings.MaximumBackgroundTransparency;
        if (MicaController.IsSupported()) SystemBackdrop = new MicaBackdrop();
        AppWindow.SetIcon(Path.Combine(AppContext.BaseDirectory, "DeskContainer.ico"));
        AppWindow.Resize(new SizeInt32(950, 760));
        ContentScroll.SizeChanged += OnContentSizeChanged;
        Navigation.SelectedItem = AppearanceTab;
        _systemColors.ColorValuesChanged += OnSystemColorsChanged;
        Closed += (_, _) =>
        {
            _systemColors.ColorValuesChanged -= OnSystemColorsChanged;
            PostPreview(0);
        };

        var settings = AppSettingsStore.LoadOrCreate(Path.GetDirectoryName(_configPath)!, out string? notice);
        Display(settings);
        _previewReady = true;
        LoadGroups(settings);
        if (notice is not null) ShowStatus("配置读取失败", notice, InfoBarSeverity.Warning);
    }

    private void OnContentSizeChanged(object sender, SizeChangedEventArgs args)
    {
        double width = args.NewSize.Width;
        SettingsContent.Width = Math.Min(width, 790);
        SettingsContent.Padding = width < 400
            ? new Thickness(16, 20, 16, 16)
            : new Thickness(32, 28, 32, 24);
    }

    private void OnNavigationChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        string? page = (args.SelectedItem as NavigationViewItem)?.Tag as string;
        AppearancePage.Visibility = page == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        SnapPage.Visibility = ReferenceEquals(args.SelectedItem, SnapTab) ? Visibility.Visible : Visibility.Collapsed;
        GroupPage.Visibility = page == "newGroup" ? Visibility.Visible : Visibility.Collapsed;
        GroupManagementPage.Visibility = page == "groups" ? Visibility.Visible : Visibility.Collapsed;
        DockPage.Visibility = page == "dock" ? Visibility.Visible : Visibility.Collapsed;
        ContentScroll.ChangeView(null, 0, null, disableAnimation: true);
    }

    private void OnReset(object sender, RoutedEventArgs args)
    {
        Display(new AppSettings());
        ShowStatus("已恢复默认值", "保存后才会写入配置文件。", InfoBarSeverity.Informational);
    }

    private void OnSave(object sender, RoutedEventArgs args)
    {
        try
        {
            AppSettingsStore.Update(_configPath, current =>
            {
                var groups = new Dictionary<Guid, GroupPreferences>(current.Groups);
                foreach (var (id, editor) in _editors)
                {
                    var updated = editor.Initial with { Title = editor.Name.Text.Trim() };
                    if (updated != editor.Initial) groups[id] = updated;
                }
                return new AppSettings
                {
                    Appearance = new GroupAppearanceSettings
                    {
                        Theme = (GroupTheme)ThemeChoice.SelectedIndex,
                        CornerStyle = (GroupCornerStyle)CornerStyle.SelectedIndex,
                        BackgroundTransparency = (int)BackgroundTransparency.Value,
                    },
                    Groups = groups,
                    Dock = DockPlatform.IsSupported ? current.Dock with
                    {
                        Enabled = DockEnabled.IsOn,
                        AutoHide = DockAutoHide.IsOn,
                    } : current.Dock,
                    GroupSnap = new GroupSnapSettings
                    {
                        Enabled = SnapEnabled.IsOn,
                        GlowEnabled = GlowEnabled.IsOn,
                        GapDip = ReadInteger(SnapGap),
                        SnapDistanceDip = ReadInteger(SnapDistance),
                        ReleaseDistanceDip = ReadInteger(ReleaseDistance),
                    },
                    NewGroup = new NewGroupSettings
                    {
                        WidthDip = ReadInteger(GroupWidth),
                        HeightDip = ReadInteger(GroupHeight),
                        CornerStyle = current.NewGroup.CornerStyle,
                    },
                };
            });
            foreach (var id in _editors.Keys.ToArray())
            {
                var editor = _editors[id];
                _editors[id] = (editor.Name, editor.Initial with { Title = editor.Name.Text.Trim() });
            }
            ShowStatus("设置已保存", "", InfoBarSeverity.Success);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowStatus("无法保存设置", exception.Message, InfoBarSeverity.Error);
        }
    }

    private static int ReadInteger(NumberBox box)
    {
        double value = box.Value;
        if (!double.IsFinite(value) || value != Math.Truncate(value) || value < box.Minimum || value > box.Maximum)
            throw new InvalidDataException($"{box.Header}需要填写范围内的整数。");
        return (int)value;
    }

    private void Display(AppSettings settings)
    {
        DockEnabled.IsEnabled = DockPlatform.IsSupported;
        DockEnabled.IsOn = DockPlatform.IsSupported && settings.Dock.Enabled;
        DockAutoHide.IsOn = settings.Dock.AutoHide;
        DockAutoHide.IsEnabled = DockEnabled.IsOn;
        DockHelp.Text = DockPlatform.IsSupported
            ? "从资源管理器拖入应用、文件或文件夹以固定。开启自动隐藏后，把鼠标移到任务栏正上方的 Dock 位置即可唤出。"
            : "Dock 需要 Windows 11。";
        SnapEnabled.IsOn = settings.GroupSnap.Enabled;
        GlowEnabled.IsOn = settings.GroupSnap.GlowEnabled;
        SnapGap.Value = settings.GroupSnap.GapDip;
        SnapDistance.Value = settings.GroupSnap.SnapDistanceDip;
        ReleaseDistance.Value = settings.GroupSnap.ReleaseDistanceDip;
        GroupWidth.Value = settings.NewGroup.WidthDip;
        GroupHeight.Value = settings.NewGroup.HeightDip;
        var appearance = settings.ResolveAppearance();
        ThemeChoice.SelectedIndex = (int)appearance.Theme;
        CornerStyle.SelectedIndex = (int)appearance.CornerStyle;
        BackgroundTransparency.Value = GroupAppearanceSettings.ClampBackgroundTransparency(appearance.BackgroundTransparency);
        UpdateTransparencyPreview();
    }

    private void OnDockToggled(object sender, RoutedEventArgs args)
    {
        if (DockAutoHide is not null) DockAutoHide.IsEnabled = DockPlatform.IsSupported && DockEnabled.IsOn;
    }

    private void OnThemeChanged(object sender, SelectionChangedEventArgs args)
    {
        if (ThemeChoice.SelectedIndex < 0) return;
        _theme = (GroupTheme)ThemeChoice.SelectedIndex;
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        Navigation.RequestedTheme = new GroupAppearanceSettings { Theme = _theme }.IsLight(DesktopAppearance.IsSystemLight)
            ? ElementTheme.Light : ElementTheme.Dark;
        UpdateTransparencyPreview();
    }

    private void OnPreviewCornerChanged(object sender, SelectionChangedEventArgs args) => UpdateTransparencyPreview();

    private void OnTransparencyChanged(object sender, RangeBaseValueChangedEventArgs args)
    {
        UpdateTransparencyPreview();
        if (_previewReady) PostPreview((nuint)args.NewValue + 1);
    }

    private void OnPreviewLoaded(object sender, RoutedEventArgs args) => UpdateTransparencyPreview();

    private void PostPreview(nuint value)
    {
        if (_desktopOwner != 0)
            Win32.PostMessage(_desktopOwner, DesktopAppearance.TransparencyPreviewMessage, value, Environment.ProcessId);
    }

    private void UpdateTransparencyPreview()
    {
        if (CurrentPreview is null) return;
        int percent = (int)BackgroundTransparency.Value;
        string value = $"{percent}%";
        TransparencyValue.Text = value;
        PreviewAmount.Text = $"当前 · {value}";

        bool light = Navigation.RequestedTheme == ElementTheme.Light;
        var palette = GroupPalette.ForTheme(light);
        var text = (SolidColorBrush)TransparencyPreview.Resources["PreviewTextBrush"];
        text.Color = ToColor(palette.Text, 255);
        SetPreview(OpaquePreview, OpaquePreviewHeader, OpaquePreviewBody, 255);
        SetPreview(CurrentPreview, CurrentPreviewHeader, CurrentPreviewBody,
            (byte)GroupAppearanceSettings.GetBackgroundAlpha(percent));
        var titleShadowColor = light ? Microsoft.UI.Colors.White : Microsoft.UI.Colors.Black;
        float titleShadowOpacity = (float)GroupAppearanceSettings.GetTextShadowOpacity(percent);
        UpdateTextShadow(PreviewTitle, PreviewTitleShadowHost, ref _titleShadow, titleShadowColor, titleShadowOpacity, Vector3.Zero);
        var fileShadowOffset = new Vector3(1, 1, 0);
        UpdateTextShadow(OpaquePreviewFile, OpaquePreviewFileShadowHost, ref _opaqueFileShadow, Microsoft.UI.Colors.Black, 1, fileShadowOffset);
        UpdateTextShadow(PreviewFile, PreviewFileShadowHost, ref _fileShadow, Microsoft.UI.Colors.Black, 1, fileShadowOffset);

        static void UpdateTextShadow(TextBlock label, Border host, ref DropShadow? shadow,
            global::Windows.UI.Color color, float opacity, Vector3 offset)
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
            if (shadow is null) return;
            shadow.Color = color;
            shadow.Opacity = opacity;
            shadow.Offset = offset;
        }

        void SetPreview(Border preview, Border header, Border body, byte alpha)
        {
            int radius = (GroupCornerStyle)CornerStyle.SelectedIndex switch
            {
                GroupCornerStyle.Small => 4,
                GroupCornerStyle.Rounded => 8,
                _ => 0,
            };
            preview.CornerRadius = new CornerRadius(radius);
            preview.BorderBrush = new SolidColorBrush(ToColor(palette.Border, 255));
            header.CornerRadius = new CornerRadius(radius, radius, 0, 0);
            body.CornerRadius = new CornerRadius(0, 0, radius, radius);
            header.Background = new SolidColorBrush(ToColor(palette.Header, alpha));
            body.Background = new SolidColorBrush(ToColor(palette.Body, alpha));
        }
    }

    private static global::Windows.UI.Color ToColor(uint color, byte alpha) =>
        global::Windows.UI.Color.FromArgb(alpha, (byte)(color & 255), (byte)(color >> 8 & 255), (byte)(color >> 16 & 255));

    private void OnSystemColorsChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => { if (_theme == GroupTheme.System) ApplyTheme(); });

    private void OnRefreshGroups(object sender, RoutedEventArgs args) =>
        LoadGroups(AppSettingsStore.LoadOrCreate(Path.GetDirectoryName(_configPath)!, out _));

    private void LoadGroups(AppSettings settings)
    {
        try
        {
            var groups = AppSettingsStore.ReadGroups(_layoutPath);
            _editors.Clear();
            GroupEditors.Children.Clear();
            foreach (var group in groups)
            {
                settings.Groups.TryGetValue(group.Id, out var preferences);
                var original = preferences ?? new GroupPreferences(group.Title);
                var editor = new TextBox { Header = "分组名称", Text = original.Title, MaxLength = 128 };
                GroupEditors.Children.Add(editor);
                _editors.Add(group.Id, (editor, original));
            }
            if (groups.Count == 0) GroupEditors.Children.Add(new TextBlock { Text = "暂无分组" });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowStatus("无法读取分组", error.Message, InfoBarSeverity.Warning);
        }
    }

    private void ShowStatus(string title, string message, InfoBarSeverity severity)
    {
        Status.Title = title;
        Status.Message = message;
        Status.Severity = severity;
        Status.IsOpen = true;
    }
}
