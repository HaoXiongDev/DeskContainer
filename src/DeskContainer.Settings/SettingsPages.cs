using DeskContainer.Core;
using DeskContainer.Windows;
using DispatcherQueue = Microsoft.UI.Dispatching.DispatcherQueue;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;
using Microsoft.UI.Reactor;
using Microsoft.UI.Reactor.Core;
using Microsoft.UI.Reactor.Hooks;
using Microsoft.UI.Reactor.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;
using Windows.System;
using Windows.UI;
using static Microsoft.UI.Reactor.Factories;

namespace DeskContainer.Settings;

internal static class SettingsUi
{
    public static Element SettingCard(Element child, ElementRef<FrameworkElement>? targetRef = null)
    {
        var card = Border(child)
            .Background(Theme.CardBackground)
            .BorderBrush(Theme.CardStroke)
            .BorderThickness(1)
            .CornerRadius(6)
            .Padding(16, 12);
        return targetRef is null ? card : card.Ref(targetRef);
    }

    public static Element SettingRow(
        string title,
        string? description,
        Element control,
        ElementRef<FrameworkElement>? targetRef = null,
        double opacity = 1.0)
    {
        var labels = string.IsNullOrEmpty(description)
            ? VStack(3, BodyStrong(title).TextWrapping(TextWrapping.Wrap))
            : VStack(3,
                BodyStrong(title).TextWrapping(TextWrapping.Wrap),
                TextBlock(description)
                    .ApplyStyle("CaptionTextBlockStyle")
                    .Foreground(Theme.SecondaryText)
                    .TextWrapping(TextWrapping.Wrap));

        var row = Grid(
            columns: [GridSize.Star(), GridSize.Auto],
            rows: [GridSize.Auto],
            labels.VAlign(VerticalAlignment.Center).Grid(column: 0),
            control.VAlign(VerticalAlignment.Center).Margin(20, 0, 0, 0).Grid(column: 1));

        var card = SettingCard(row, targetRef);
        return opacity < 1.0 ? card.Opacity(opacity) : card;
    }

    public static Element PageHeading(string text) =>
        Title(text).Margin(0, 0, 0, 14);

    public static void ScheduleFocus(
        FocusRequest? request,
        Func<SettingId, (FrameworkElement? Target, Control? FocusTarget)> resolver)
    {
        if (request is null)
        {
            return;
        }

        var dispatcher = ReactorApp.UIDispatcher ?? DispatcherQueue.GetForCurrentThread();
        dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            var (target, focusTarget) = resolver(request.Id);
            target?.StartBringIntoView();
            focusTarget?.Focus(FocusState.Programmatic);
        });
    }

    public static IDisposable? AttachSliderCommitHandlers(Slider? slider, Action onCommit)
    {
        if (slider is null)
        {
            return null;
        }

        void OnPointerCaptureLost(object sender, PointerRoutedEventArgs args) => onCommit();
        void OnLostFocus(object sender, RoutedEventArgs args) => onCommit();

        slider.PointerCaptureLost += OnPointerCaptureLost;
        slider.LostFocus += OnLostFocus;
        return new SubscriptionCleanup(() =>
        {
            slider.PointerCaptureLost -= OnPointerCaptureLost;
            slider.LostFocus -= OnLostFocus;
        });
    }

    public sealed class SubscriptionCleanup : IDisposable
    {
        private readonly Action _dispose;

        public SubscriptionCleanup(Action dispose)
        {
            _dispose = dispose;
        }

        public void Dispose() => _dispose();
    }
}

internal sealed class AppearancePage : Component<AppearancePageProps>
{
    public override Element Render()
    {
        var props = Props;
        var appearance = props.Settings.ResolveAppearance();
        var light = props.ActualTheme == ElementTheme.Light;
        var isHighContrast = props.IsHighContrast;

        var opacityRowRef = this.UseElementRef<FrameworkElement>();
        var opacitySliderRef = this.UseElementRef<Control>();
        var themeRowRef = this.UseElementRef<FrameworkElement>();
        var themeComboRef = this.UseElementRef<Control>();
        var iconRowRef = this.UseElementRef<FrameworkElement>();
        var iconComboRef = this.UseElementRef<Control>();
        var cornerRowRef = this.UseElementRef<FrameworkElement>();
        var cornerComboRef = this.UseElementRef<Control>();

        var commitRef = UseRef(props.OnTransparencyCommit);
        commitRef.Current = props.OnTransparencyCommit;

        UseEffect(() =>
        {
            var subscription  = SettingsUi.AttachSliderCommitHandlers(
            opacitySliderRef.Current as Slider,
            () => commitRef.Current());
            return () => subscription?.Dispose();
        });

        UseEffect(() => SettingsUi.ScheduleFocus(props.FocusRequest, id => id switch
        {
            SettingId.Opacity => (opacityRowRef.Current, opacitySliderRef.Current),
            SettingId.Theme => (themeRowRef.Current, themeComboRef.Current),
            SettingId.IconStyle => (iconRowRef.Current, iconComboRef.Current),
            SettingId.Corner => (cornerRowRef.Current, cornerComboRef.Current),
            _ => (null, null),
        }), props.FocusRequest);

        var wallpaperBrushes = UseMemo(() => CreateWallpaperBrushes(light, isHighContrast), light, isHighContrast);

        var palette = GroupPalette.ForTheme(light);
        byte bodyAlpha = (byte)GroupAppearanceSettings.GetBackgroundAlpha(props.TransparencyPercent);
        byte headerAlpha = (byte)GroupAppearanceSettings.GetTitleBarAlpha(props.TransparencyPercent);
        int radius = GroupAppearanceSettings.GetCornerRadiusDip(appearance.CornerStyle);

        var previewTextBrush = CreateSolidBrush(SettingsHelpers.ToColor(palette.Text, 255));
        var previewHeaderBrush = CreateSolidBrush(SettingsHelpers.ToColor(palette.Header, headerAlpha));
        var previewBodyBrush = CreateSolidBrush(SettingsHelpers.ToColor(palette.Body, bodyAlpha));
        var previewBorderBrush = CreateSolidBrush(light
            ? Color.FromArgb(196, 255, 255, 255)
            : Color.FromArgb(52, 255, 255, 255));

        var previewGroup = Border(
            VStack(0,
                Border(
                    Grid(
                        columns: [GridSize.Star(), GridSize.Auto],
                        rows: [GridSize.Auto],
                        TextBlock(Strings.Get("Workspace/Text"))
                            .SemiBold()
                            .Foreground(previewTextBrush)
                            .Grid(column: 0),
                        TextBlock(Strings.Get("PreviewCount/Text"))
                            .FontSize(12)
                            .Foreground(previewTextBrush)
                            .Grid(column: 1)))
                    .Padding(12, 8)
                    .CornerRadius(radius, radius, 0, 0)
                    .Background(previewHeaderBrush),
                Border(
                    HStack(22,
                        VStack(5, Icon(SymbolIcon("Folder")), TextBlock(Strings.Get("Projects/Text")).FontSize(12)),
                        VStack(5, Icon(SymbolIcon("Document")), TextBlock(Strings.Get("Plan/Text")).FontSize(12)),
                        VStack(5, Icon(SymbolIcon("Pictures")), TextBlock(Strings.Get("Image/Text")).FontSize(12)))
                        .HAlign(HorizontalAlignment.Center))
                    .Padding(16)
                    .CornerRadius(0, 0, radius, radius)
                    .Background(previewBodyBrush)))
            .Width(276)
            .HAlign(HorizontalAlignment.Center)
            .VAlign(VerticalAlignment.Center)
            .BorderThickness(1)
            .CornerRadius(radius)
            .BorderBrush(previewBorderBrush);

        var wallpaperLayers = isHighContrast
            ? Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Star()],
                Border(Empty()).CornerRadius(6).Background(Theme.Ref("SystemColorWindowColorBrush")),
                previewGroup)
            : Grid(
                columns: [GridSize.Star()],
                rows: [GridSize.Star()],
                Border(Empty()).CornerRadius(6).Background(wallpaperBrushes.Base),
                Border(Empty()).CornerRadius(6).Background(wallpaperBrushes.Glow1),
                Border(Empty()).CornerRadius(6).Background(wallpaperBrushes.Glow2),
                Border(Empty()).CornerRadius(6).Background(wallpaperBrushes.Glow3),
                previewGroup);

        var previewCard = SettingsUi.SettingCard(
            VStack(12,
                BodyStrong(Strings.Get("Preview/Text")),
                wallpaperLayers.MinHeight(190)));

        int themeIndex = appearance.Theme switch
        {
            GroupTheme.Light => 1,
            GroupTheme.Dark => 2,
            _ => 0,
        };

        int cornerIndex = GroupAppearanceSettings.GetCornerRadiusDip(appearance.CornerStyle) > 0 ? 0 : 1;

        var opacityControl = HStack(10,
            Slider(
                props.TransparencyPercent,
                0,
                GroupAppearanceSettings.MaximumBackgroundTransparency,
                value => props.OnTransparencyChanging((int)Math.Round(value)))
                .StepFrequency(1)
                .Width(132)
                .AutomationName(Strings.Get("Opacity/Text"))
                .Ref(opacitySliderRef),
            TextBlock($"{props.TransparencyPercent}%")
                .Width(50)
                .VAlign(VerticalAlignment.Center));

        var themeControl = ComboBox(
            [
                Strings.Get("SystemOption/Content"),
                Strings.Get("Light/Content"),
                Strings.Get("Dark/Content"),
            ],
            themeIndex,
            index =>
            {
                if (index < 0)
                {
                    return;
                }

                props.OnThemeChanged(index switch
                {
                    1 => GroupTheme.Light,
                    2 => GroupTheme.Dark,
                    _ => GroupTheme.System,
                });
            })
            .MinWidth(128)
            .AutomationName(Strings.Get("Theme/Text"))
            .Ref(themeComboRef);

        var iconControl = ComboBox(
            [
                Strings.Get("Native/Content"),
                Strings.Get("Relief/Content"),
                Strings.Get("Material/Content"),
            ],
            (int)appearance.IconStyle,
            index =>
            {
                if (index >= 0)
                {
                    props.OnIconStyleChanged((IconStyle)index);
                }
            })
            .MinWidth(128)
            .AutomationName(Strings.Get("IconStyle/Text"))
            .Ref(iconComboRef);

        var cornerControl = ComboBox(
            [
                Strings.Get("Rounded/Content"),
                Strings.Get("Square/Content"),
            ],
            cornerIndex,
            index =>
            {
                if (index >= 0)
                {
                    props.OnCornerStyleChanged(index == 0 ? GroupCornerStyle.Small : GroupCornerStyle.Square);
                }
            })
            .MinWidth(128)
            .AutomationName(Strings.Get("Corner/Text"))
            .Ref(cornerComboRef);

        return VStack(8,
            SettingsUi.PageHeading(Strings.Get("AppearanceHeading/Text")),
            previewCard,
            SettingsUi.SettingRow(Strings.Get("Opacity/Text"), Strings.Get("OpacityDescription/Text"), opacityControl, opacityRowRef),
            SettingsUi.SettingRow(Strings.Get("Theme/Text"), Strings.Get("ThemeDescription/Text"), themeControl, themeRowRef),
            SettingsUi.SettingRow(Strings.Get("IconStyle/Text"), Strings.Get("IconDescription/Text"), iconControl, iconRowRef),
            SettingsUi.SettingRow(Strings.Get("Corner/Text"), Strings.Get("CornerDescription/Text"), cornerControl, cornerRowRef));
    }

    private static SolidColorBrush CreateSolidBrush(Color color) => new(color);

    private sealed record WallpaperBrushSet(Brush Base, Brush Glow1, Brush Glow2, Brush Glow3);

    private static WallpaperBrushSet CreateWallpaperBrushes(bool light, bool highContrast)
    {
        if (highContrast)
        {
            var transparent = new SolidColorBrush(Color.FromArgb(0, 0, 0, 0));
            return new WallpaperBrushSet(transparent, transparent, transparent, transparent);
        }

        if (light)
        {
            return new WallpaperBrushSet(
                CreateLinear(Color.FromArgb(255, 0xDB, 0xEA, 0xFE), Color.FromArgb(255, 0xEF, 0xF6, 0xFF)),
                CreateRadial(new Point(0.22, 0.28), 0.55, Color.FromArgb(0xCC, 0x7D, 0xB9, 0xFF), Color.FromArgb(0x00, 0x7D, 0xB9, 0xFF)),
                CreateRadial(new Point(0.80, 0.72), 0.55, Color.FromArgb(0xA6, 0xC4, 0xAF, 0xFF), Color.FromArgb(0x00, 0xC4, 0xAF, 0xFF)),
                CreateRadial(new Point(0.70, 0.20), 0.48, Color.FromArgb(0x99, 0x8C, 0xE6, 0xFA), Color.FromArgb(0x00, 0x8C, 0xE6, 0xFA)));
        }

        return new WallpaperBrushSet(
            CreateLinear(Color.FromArgb(255, 0x0E, 0x13, 0x24), Color.FromArgb(255, 0x17, 0x1E, 0x36)),
            CreateRadial(new Point(0.22, 0.28), 0.55, Color.FromArgb(0x85, 0x38, 0x80, 0xFF), Color.FromArgb(0x00, 0x38, 0x80, 0xFF)),
            CreateRadial(new Point(0.80, 0.72), 0.55, Color.FromArgb(0x6B, 0x9B, 0x59, 0xFF), Color.FromArgb(0x00, 0x9B, 0x59, 0xFF)),
            CreateRadial(new Point(0.68, 0.18), 0.45, Color.FromArgb(0x40, 0x2D, 0xD4, 0xBF), Color.FromArgb(0x00, 0x2D, 0xD4, 0xBF)));
    }

    private static LinearGradientBrush CreateLinear(Color start, Color end)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 1),
        };
        brush.GradientStops.Add(new GradientStop { Color = start, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = end, Offset = 1 });
        return brush;
    }

    private static RadialGradientBrush CreateRadial(Point center, double radius, Color inner, Color outer)
    {
        var brush = new RadialGradientBrush
        {
            Center = center,
            GradientOrigin = center,
            RadiusX = radius,
            RadiusY = radius,
        };
        brush.GradientStops.Add(new GradientStop { Color = inner, Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = outer, Offset = 1 });
        return brush;
    }
}

internal sealed class LayoutPage : Component<LayoutPageProps>
{
    public override Element Render()
    {
        var props = Props;
        var snap = props.Settings.GroupSnap;
        var newGroup = props.Settings.NewGroup;

        var snapRowRef = this.UseElementRef<FrameworkElement>();
        var snapToggleRef = this.UseElementRef<Control>();
        var screenRowRef = this.UseElementRef<FrameworkElement>();
        var screenToggleRef = this.UseElementRef<Control>();
        var modeRowRef = this.UseElementRef<FrameworkElement>();
        var modeComboRef = this.UseElementRef<Control>();
        var glowRowRef = this.UseElementRef<FrameworkElement>();
        var glowToggleRef = this.UseElementRef<Control>();
        var distancesExpanderRef = this.UseElementRef<FrameworkElement>();
        var collapseExpanderRef = this.UseElementRef<FrameworkElement>();
        var sizeRowRef = this.UseElementRef<FrameworkElement>();
        var widthBoxRef = this.UseElementRef<Control>();
        var heightBoxRef = this.UseElementRef<Control>();
        var gapSliderRef = this.UseElementRef<Control>();
        var snapDistSliderRef = this.UseElementRef<Control>();
        var releaseDistSliderRef = this.UseElementRef<Control>();

        var snapCommitRef = UseRef(props.OnSnapNumbersCommit);
        snapCommitRef.Current = props.OnSnapNumbersCommit;
        var newGroupRef = UseRef(newGroup);
        newGroupRef.Current = newGroup;

        UseEffect(() =>
        {
            var disposables = new List<IDisposable>();
            foreach (var sliderRef in new[] { gapSliderRef, snapDistSliderRef, releaseDistSliderRef })
            {
                if (SettingsUi.AttachSliderCommitHandlers(sliderRef.Current as Slider, () => snapCommitRef.Current()) is { } d)
                {
                    disposables.Add(d);
                }
            }

            return () =>
            {
                foreach (var disposable in disposables)
                {
                    disposable.Dispose();
                }
            };
        }, props.SnapExpanded);

        UseEffect(() =>
        {
            var widthBox = widthBoxRef.Current as NumberBox;
            var heightBox = heightBoxRef.Current as NumberBox;
            if (widthBox is null && heightBox is null)
            {
                return static () => { };
            }

            void OnWidthLostFocus(object sender, RoutedEventArgs args)
            {
                if (double.IsNaN(widthBox!.Value))
                {
                    widthBox.Value = newGroupRef.Current.WidthDip;
                }
            }

            void OnHeightLostFocus(object sender, RoutedEventArgs args)
            {
                if (double.IsNaN(heightBox!.Value))
                {
                    heightBox.Value = newGroupRef.Current.HeightDip;
                }
            }

            if (widthBox is not null)
            {
                widthBox.LostFocus += OnWidthLostFocus;
            }

            if (heightBox is not null)
            {
                heightBox.LostFocus += OnHeightLostFocus;
            }

            return () =>
            {
                if (widthBox is not null)
                {
                    widthBox.LostFocus -= OnWidthLostFocus;
                }

                if (heightBox is not null)
                {
                    heightBox.LostFocus -= OnHeightLostFocus;
                }
            };
        });

        UseEffect(() => SettingsUi.ScheduleFocus(props.FocusRequest, id => id switch
        {
            SettingId.Snap => (snapRowRef.Current, snapToggleRef.Current),
            SettingId.ScreenEdge => (screenRowRef.Current, screenToggleRef.Current),
            SettingId.ScreenGap => (modeRowRef.Current, modeComboRef.Current),
            SettingId.Glow => (glowRowRef.Current, glowToggleRef.Current),
            SettingId.Distances => (distancesExpanderRef.Current, distancesExpanderRef.Current as Control),
            SettingId.Collapse => (collapseExpanderRef.Current, collapseExpanderRef.Current as Control),
            SettingId.Size => (sizeRowRef.Current, widthBoxRef.Current),
            _ => (null, null),
        }), props.FocusRequest);

        int gapMax = Math.Max(32, snap.GapDip);
        int snapDistMax = Math.Max(40, snap.SnapDistanceDip);
        int releaseDistMax = Math.Max(60, snap.ReleaseDistanceDip);
        string speedName = props.Settings.CollapseAnimationSpeed == CollapseAnimationSpeed.Fast
            ? Strings.Get("Fast/Content")
            : Strings.Get("Moderate/Content");

        var snapToggle = ToggleSwitch(snap.Enabled, props.OnSnapEnabledChanged)
            .AutomationName(Strings.Get("Snap/Text"))
            .Ref(snapToggleRef);

        bool screenEnabled = snap.Enabled && snap.ScreenEdgeEnabled;
        var screenToggle = ToggleSwitch(snap.ScreenEdgeEnabled, props.OnScreenEdgeChanged)
            .IsEnabled(snap.Enabled)
            .AutomationName(Strings.Get("ScreenEdge/Text"))
            .Ref(screenToggleRef);
        var screenMode = ComboBox(
            [Strings.Get("KeepGap"), Strings.Get("ZeroGap")],
            snap.KeepScreenGap ? 0 : 1,
            index =>
            {
                if (index is 0 or 1) props.OnKeepScreenGapChanged(index == 0);
            })
            .MinWidth(160)
            .IsEnabled(screenEnabled)
            .AutomationName(Strings.Get("ScreenGap/Text"))
            .Ref(modeComboRef);

        var glowToggle = ToggleSwitch(snap.GlowEnabled, props.OnGlowEnabledChanged)
            .IsEnabled(snap.Enabled)
            .AutomationName(Strings.Get("Glow/Text"))
            .Ref(glowToggleRef);

        var distancesContent = VStack(6,
            SettingsUi.SettingRow(
                Strings.Get("Gap/Text"),
                null,
                HStack(10,
                    Slider(props.SnapGap, 0, gapMax, value =>
                        props.OnSnapNumbersChanging((int)Math.Round(value), props.SnapDistance, props.ReleaseDistance))
                        .StepFrequency(1)
                        .Width(132)
                        .AutomationName(Strings.Get("Gap/Text"))
                        .Ref(gapSliderRef),
                    TextBlock($"{props.SnapGap} px").Width(50).VAlign(VerticalAlignment.Center))),
            SettingsUi.SettingRow(
                Strings.Get("SnapDistance/Text"),
                null,
                HStack(10,
                    Slider(props.SnapDistance, 0, snapDistMax, value =>
                    {
                        int nextSnap = (int)Math.Round(value);
                        int nextRelease = Math.Max(props.ReleaseDistance, nextSnap);
                        props.OnSnapNumbersChanging(props.SnapGap, nextSnap, nextRelease);
                    })
                        .StepFrequency(1)
                        .Width(132)
                        .AutomationName(Strings.Get("SnapDistance/Text"))
                        .Ref(snapDistSliderRef),
                    TextBlock($"{props.SnapDistance} px").Width(50).VAlign(VerticalAlignment.Center))),
            SettingsUi.SettingRow(
                Strings.Get("ReleaseDistance/Text"),
                null,
                HStack(10,
                    Slider(props.ReleaseDistance, props.SnapDistance, releaseDistMax, value =>
                        props.OnSnapNumbersChanging(props.SnapGap, props.SnapDistance, (int)Math.Round(value)))
                        .StepFrequency(1)
                        .Width(132)
                        .AutomationName(Strings.Get("ReleaseDistance/Text"))
                        .Ref(releaseDistSliderRef),
                    TextBlock($"{props.ReleaseDistance} px").Width(50).VAlign(VerticalAlignment.Center))));

        var distancesExpander = Expander(
            Strings.Get("Distances/Text"),
            distancesContent,
            isExpanded: snap.Enabled && props.SnapExpanded,
            onIsExpandedChanged: props.OnSnapExpandedChanged)
            .HeaderContent(
                VStack(3,
                    TextBlock(Strings.Get("Distances/Text")),
                    TextBlock(Strings.Format("SnapSummary", props.SnapGap, props.SnapDistance, props.ReleaseDistance))
                        .ApplyStyle("CaptionTextBlockStyle")
                        .Foreground(Theme.SecondaryText)
                        .TextWrapping(TextWrapping.Wrap)))
            .HAlign(HorizontalAlignment.Stretch)
            .HorizontalContentAlignment(HorizontalAlignment.Stretch)
            .IsEnabled(snap.Enabled)
            .Ref(distancesExpanderRef);

        var collapseContent = VStack(6,
            SettingsUi.SettingRow(
                Strings.Get("DoubleClick/Text"),
                null,
                ToggleSwitch(props.Settings.EnableCollapse, props.OnCollapseEnabledChanged)
                    .AutomationName(Strings.Get("DoubleClick/Text"))),
            SettingsUi.SettingRow(
                Strings.Get("Speed/Text"),
                null,
                ComboBox(
                    [Strings.Get("Fast/Content"), Strings.Get("Moderate/Content")],
                    props.Settings.CollapseAnimationSpeed == CollapseAnimationSpeed.Fast ? 0 : 1,
                    index =>
                    {
                        if (index >= 0)
                        {
                            props.OnCollapseSpeedChanged(index == 0
                                ? CollapseAnimationSpeed.Fast
                                : CollapseAnimationSpeed.Moderate);
                        }
                    })
                    .MinWidth(128)
                    .IsEnabled(props.Settings.EnableCollapse)
                    .AutomationName(Strings.Get("Speed/Text")),
                opacity: props.Settings.EnableCollapse ? 1.0 : 0.48));

        var collapseExpander = Expander(
            Strings.Get("Collapse/Text"),
            collapseContent,
            isExpanded: props.CollapseExpanded,
            onIsExpandedChanged: props.OnCollapseExpandedChanged)
            .HeaderContent(
                VStack(3,
                    TextBlock(Strings.Get("Collapse/Text")),
                    TextBlock(props.Settings.EnableCollapse
                        ? Strings.Format("CollapseSummary", speedName)
                        : Strings.Get("Off"))
                        .ApplyStyle("CaptionTextBlockStyle")
                        .Foreground(Theme.SecondaryText)))
            .HAlign(HorizontalAlignment.Stretch)
            .HorizontalContentAlignment(HorizontalAlignment.Stretch)
            .Ref(collapseExpanderRef);

        var sizeControls = HStack(10,
            NumberBox(
                newGroup.WidthDip,
                value =>
                {
                    if (!double.IsNaN(value))
                    {
                        props.OnNewGroupSizeChanged(
                            SettingsHelpers.ClampToInt(value, 140, 10_000),
                            newGroup.HeightDip);
                    }
                },
                header: Strings.Get("Width/Header"))
                .Range(140, 10_000)
                .Width(102)
                .Ref(widthBoxRef),
            NumberBox(
                newGroup.HeightDip,
                value =>
                {
                    if (!double.IsNaN(value))
                    {
                        props.OnNewGroupSizeChanged(
                            newGroup.WidthDip,
                            SettingsHelpers.ClampToInt(value, 100, 10_000));
                    }
                },
                header: Strings.Get("Height/Header"))
                .Range(100, 10_000)
                .Width(102)
                .Ref(heightBoxRef));

        return VStack(8,
            SettingsUi.PageHeading(Strings.Get("LayoutHeading/Text")),
            SettingsUi.SettingRow(Strings.Get("Snap/Text"), Strings.Get("SnapDescription/Text"), snapToggle, snapRowRef),
            SettingsUi.SettingRow(Strings.Get("ScreenEdge/Text"), null, screenToggle, screenRowRef,
                opacity: snap.Enabled ? 1.0 : 0.48),
            SettingsUi.SettingRow(Strings.Get("ScreenGap/Text"), Strings.Get("ScreenGapDescription/Text"), screenMode, modeRowRef,
                opacity: screenEnabled ? 1.0 : 0.48),
            SettingsUi.SettingRow(
                Strings.Get("Glow/Text"),
                Strings.Get("GlowDescription/Text"),
                glowToggle,
                glowRowRef,
                opacity: snap.Enabled ? 1.0 : 0.48),
            distancesExpander,
            collapseExpander,
            SettingsUi.SettingRow(Strings.Get("Size/Text"), Strings.Get("SizeDescription/Text"), sizeControls, sizeRowRef));
    }
}

internal sealed class GroupsPage : Component<GroupsPageProps>
{
    public override Element Render()
    {
        var props = Props;
        var groupsCardRef = this.UseElementRef<FrameworkElement>();

        UseEffect(() => SettingsUi.ScheduleFocus(props.FocusRequest, id => id == SettingId.Rename
            ? (groupsCardRef.Current, null)
            : (null, null)), props.FocusRequest);

        var headerCard = SettingsUi.SettingRow(
            Strings.Get("Rename/Text"),
            props.GroupsState.HeaderText,
            Button(Strings.Get("Refresh/Content"), props.OnRefresh),
            groupsCardRef);

        Element listContent = props.GroupsState.Items.Count == 0
            ? TextBlock(Strings.Get("NoGroups")).Margin(0, 8, 0, 0)
            : VStack(6,
                props.GroupsState.Items
                    .Select(item => Component<GroupEditorRow, GroupEditorRowProps>(
                        new GroupEditorRowProps(
                            item.Id,
                            item.Title,
                            item.ItemCount,
                            props.OnDraftChanged,
                            props.OnCommit))
                        .WithKey(item.Id.ToString("N")))
                    .ToArray());

        return VStack(8,
            SettingsUi.PageHeading(Strings.Get("GroupsHeading/Text")),
            headerCard,
            listContent);
    }
}

internal sealed class GroupEditorRow : Component<GroupEditorRowProps>
{
    public override Element Render()
    {
        var props = Props;
        var (text, setText) = UseState(props.InitialTitle);
        var (showError, setShowError) = UseState(false);
        var textBoxRef = this.UseElementRef<Control>();

        var textRef = UseRef(text);
        textRef.Current = text;
        var propsRef = UseRef(props);
        propsRef.Current = props;

        UseEffect(() =>
        {
            setText(props.InitialTitle);
            setShowError(false);
        }, props.InitialTitle);

        void Commit(bool showSavedFeedback)
        {
            var currentProps = propsRef.Current;
            string currentText = textRef.Current;
            if (string.IsNullOrWhiteSpace(currentText))
            {
                setShowError(true);
                return;
            }

            setShowError(false);
            string trimmed = currentText.Trim();
            bool saved = currentProps.OnCommit(currentProps.GroupId, trimmed, showSavedFeedback);
            setText(saved ? trimmed : currentProps.InitialTitle);
        }

        UseEffect(() =>
        {
            if (textBoxRef.Current is not TextBox box)
            {
                return static () => { };
            }

            void OnKeyDown(object sender, KeyRoutedEventArgs args)
            {
                if (args.Key == VirtualKey.Enter)
                {
                    args.Handled = true;
                    Commit(showSavedFeedback: true);
                }
                else if (args.Key == VirtualKey.Escape)
                {
                    args.Handled = true;
                    string initial = propsRef.Current.InitialTitle;
                    setText(initial);
                    propsRef.Current.OnDraftChanged(propsRef.Current.GroupId, initial);
                    setShowError(false);
                }
            }

            box.KeyDown += OnKeyDown;
            return () => box.KeyDown -= OnKeyDown;
        });

        string captionText = props.ItemCount == 1
            ? Strings.Get("OneItem")
            : Strings.Format("ItemCount", props.ItemCount);

        var rowGrid = Grid(
            columns: [GridSize.Star(), GridSize.Auto, GridSize.Auto],
            rows: [GridSize.Auto],
            TextBox(text, value =>
            {
                setText(value);
                props.OnDraftChanged(props.GroupId, value);
                if (showError && !string.IsNullOrWhiteSpace(value))
                {
                    setShowError(false);
                }
            })
                .MaxLength(GroupTitleDialog.MaximumLength)
                .AutomationName(Strings.Format("RenameLabel", props.InitialTitle))
                .Ref(textBoxRef)
                .Grid(column: 0),
            TextBlock(captionText)
                .VAlign(VerticalAlignment.Center)
                .Margin(12, 0, 0, 0)
                .Grid(column: 1),
            Button(Strings.Get("Save"), () => Commit(showSavedFeedback: true))
                .VAlign(VerticalAlignment.Center)
                .Margin(12, 0, 0, 0)
                .Grid(column: 2));

        Element content = showError
            ? VStack(4,
                rowGrid,
                TextBlock(Strings.Get("MissingName"))
                    .ApplyStyle("CaptionTextBlockStyle")
                    .Foreground(Theme.SystemCritical))
            : rowGrid;

        return SettingsUi.SettingCard(content);
    }
}

internal sealed class GeneralPage : Component<GeneralPageProps>
{
    public override Element Render()
    {
        var props = Props;

        var languageRowRef = this.UseElementRef<FrameworkElement>();
        var languageComboRef = this.UseElementRef<Control>();
        var startupRowRef = this.UseElementRef<FrameworkElement>();
        var startupToggleRef = this.UseElementRef<Control>();
        var diagnosticsRowRef = this.UseElementRef<FrameworkElement>();
        var diagnosticsToggleRef = this.UseElementRef<Control>();
        var configRowRef = this.UseElementRef<FrameworkElement>();
        var resetRowRef = this.UseElementRef<FrameworkElement>();

        UseEffect(() => SettingsUi.ScheduleFocus(props.FocusRequest, id => id switch
        {
            SettingId.Language => (languageRowRef.Current, languageComboRef.Current),
            SettingId.Startup => (startupRowRef.Current, startupToggleRef.Current),
            SettingId.Diagnostics => (diagnosticsRowRef.Current, diagnosticsToggleRef.Current),
            SettingId.Config => (configRowRef.Current, null),
            SettingId.Reset => (resetRowRef.Current, null),
            _ => (null, null),
        }), props.FocusRequest);

        var languageControl = ComboBox(
            [
                Strings.Get("SystemOption/Content"),
                "简体中文",
                "繁體中文",
                "English",
            ],
            SettingsLanguages.IndexOf(props.Settings.SettingsLanguage),
            props.OnLanguageChanged)
            .MinWidth(156)
            .AutomationName(Strings.Get("DisplayLanguage/Text"))
            .Ref(languageComboRef);

        var startupToggle = ToggleSwitch(props.Settings.LaunchAtSignIn, props.OnLaunchAtSignInChanged)
            .AutomationName(Strings.Get("Startup/Text"))
            .Ref(startupToggleRef);

        Element? startupBanner = props.Startup.Banner.IsOpen
            ? InfoBar(props.Startup.Banner.Title, props.Startup.Banner.Message)
                .Severity(SettingsHelpers.ToInfoBarSeverity(props.Startup.Banner.Severity))
                .IsClosable(false) with
            {
                IsOpen = true,
                ActionButtonContent = props.Startup.Banner.ActionText,
                OnActionButtonClick = props.Startup.Banner.ActionText is not null
                    ? props.OnRepairStartup
                    : null,
            }
            : null;

        var diagnosticsToggle = ToggleSwitch(
            props.Diagnostics.Enabled == true,
            props.OnCrashDiagnosticsChanged)
            .IsEnabled(props.Diagnostics.Enabled.HasValue && !props.Diagnostics.IsBusy)
            .AutomationName(Strings.Get("Diagnostics/Text"))
            .ToolTip(CrashDiagnostics.Folder)
            .Ref(diagnosticsToggleRef);

        var configRow = SettingsUi.SettingCard(
            Grid(
                columns: [GridSize.Star(), GridSize.Auto],
                rows: [GridSize.Auto],
                VStack(3,
                    BodyStrong(Strings.Get("Config/Text")).TextWrapping(TextWrapping.Wrap),
                    TextBlock(props.ConfigPath)
                        .ApplyStyle("CaptionTextBlockStyle")
                        .Foreground(Theme.SecondaryText)
                        .TextWrapping(TextWrapping.Wrap)
                        .ToolTip(props.ConfigPath))
                    .VAlign(VerticalAlignment.Center)
                    .Grid(column: 0),
                Button(Strings.Get("OpenLocation/Content"), props.OnOpenConfigFolder)
                    .VAlign(VerticalAlignment.Center)
                    .Margin(20, 0, 0, 0)
                    .Grid(column: 1)),
            configRowRef);

        return VStack(8,
            SettingsUi.PageHeading(Strings.Get("GeneralHeading/Text")),
            SettingsUi.SettingRow(
                Strings.Get("DisplayLanguage/Text"),
                Strings.Get("LanguageDescription/Text"),
                languageControl,
                languageRowRef),
            SettingsUi.SettingRow(
                Strings.Get("Startup/Text"),
                props.Startup.Description,
                startupToggle,
                startupRowRef),
            startupBanner,
            SettingsUi.SettingRow(
                Strings.Get("Diagnostics/Text"),
                props.Diagnostics.Description,
                diagnosticsToggle,
                diagnosticsRowRef),
            configRow,
            SettingsUi.SettingRow(
                Strings.Get("Reset/Text"),
                Strings.Get("ResetDescription/Text"),
                Button(Strings.Get("ResetButton/Content"), props.OnResetRequested),
                resetRowRef));
    }
}
