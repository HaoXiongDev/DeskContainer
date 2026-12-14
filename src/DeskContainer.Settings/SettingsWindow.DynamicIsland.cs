using DeskContainer.Core;
using DeskContainer.Core.DynamicIsland;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using IoPath = System.IO.Path;

namespace DeskContainer.Settings;

public sealed partial class SettingsWindow
{
    private void DisplayDynamicIsland(AppSettings settings)
    {
        var island = settings.ResolveDynamicIsland();
        IslandEnabled.IsOn = island.Enabled;
        IslandMaterialSelector.SelectedIndex = island.Material switch
        {
            IslandMaterialPreset.FollowSystem => 0,
            IslandMaterialPreset.DarkAcrylic => 1,
            IslandMaterialPreset.LightAcrylic => 2,
            IslandMaterialPreset.MicaAlt => 3,
            _ => 1,
        };
        IslandAccentSelector.SelectedIndex = island.Accent switch
        {
            IslandAccentPreset.FollowSystem => 0,
            IslandAccentPreset.Blue => 1,
            IslandAccentPreset.Purple => 2,
            IslandAccentPreset.Pink => 3,
            _ => 1,
        };
        IslandQuietFullscreen.IsOn = island.QuietInFullscreen;
        IslandAltClickThrough.IsOn = island.EnableAltClickThrough;
        IslandHotkeySelector.SelectedIndex = island.UseFallbackHotkey ? 1 : 0;
        UpdateIslandDependentControls(island.Enabled);
    }

    private void UpdateIslandDependentControls(bool enabled)
    {
        IslandMaterialSelector.IsEnabled = enabled;
        IslandAccentSelector.IsEnabled = enabled;
        IslandQuietFullscreen.IsEnabled = enabled;
        IslandAltClickThrough.IsEnabled = enabled;
        IslandHotkeySelector.IsEnabled = enabled;
    }

    private void OnIslandEnabledToggled(object sender, RoutedEventArgs e)
    {
        if (IsSuppressed) return;
        bool next = IslandEnabled.IsOn;
        UpdateIslandDependentControls(next);
        TryPersist(current => current.WithDynamicIsland(CloneIsland(current.ResolveDynamicIsland(), enabled: next)));
    }

    private void OnIslandMaterialChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsSuppressed || IslandMaterialSelector.SelectedIndex < 0) return;
        var material = IslandMaterialSelector.SelectedIndex switch
        {
            0 => IslandMaterialPreset.FollowSystem,
            2 => IslandMaterialPreset.LightAcrylic,
            3 => IslandMaterialPreset.MicaAlt,
            _ => IslandMaterialPreset.DarkAcrylic,
        };
        TryPersist(current => current.WithDynamicIsland(CloneIsland(current.ResolveDynamicIsland(), material: material)));
    }

    private void OnIslandAccentChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsSuppressed || IslandAccentSelector.SelectedIndex < 0) return;
        var accent = IslandAccentSelector.SelectedIndex switch
        {
            0 => IslandAccentPreset.FollowSystem,
            2 => IslandAccentPreset.Purple,
            3 => IslandAccentPreset.Pink,
            _ => IslandAccentPreset.Blue,
        };
        TryPersist(current => current.WithDynamicIsland(CloneIsland(current.ResolveDynamicIsland(), accent: accent)));
    }

    private void OnIslandQuietFullscreenToggled(object sender, RoutedEventArgs e)
    {
        if (IsSuppressed) return;
        bool quiet = IslandQuietFullscreen.IsOn;
        TryPersist(current => current.WithDynamicIsland(CloneIsland(current.ResolveDynamicIsland(), quietInFullscreen: quiet)));
    }

    private void OnIslandAltClickThroughToggled(object sender, RoutedEventArgs e)
    {
        if (IsSuppressed) return;
        bool enableAlt = IslandAltClickThrough.IsOn;
        TryPersist(current => current.WithDynamicIsland(CloneIsland(current.ResolveDynamicIsland(), enableAltClickThrough: enableAlt)));
    }

    private void OnIslandHotkeyChanged(object sender, SelectionChangedEventArgs e)
    {
        if (IsSuppressed || IslandHotkeySelector.SelectedIndex < 0) return;
        bool useFallback = IslandHotkeySelector.SelectedIndex == 1;
        TryPersist(current => current.WithDynamicIsland(CloneIsland(current.ResolveDynamicIsland(), useFallbackHotkey: useFallback)));
        IslandHotkeyStatusText.Text = useFallback ? "当前热键：Ctrl + Alt + Space" : "当前热键：Alt + Space";
    }

    private void OnRefreshIslandComponents(object sender, RoutedEventArgs e) =>
        RefreshIslandComponents(_currentSettings);

    private void RefreshIslandComponents(AppSettings settings)
    {
        IslandComponentsPanel.Children.Clear();
        string dataDir = IoPath.GetDirectoryName(_layoutPath) ?? AppContext.BaseDirectory;
        var catalog = DynamicIslandCatalogStore.Load(dataDir);
        IslandHotkeyStatusText.Text = $"当前热键：{catalog.HotkeyStatus}";

        if (catalog.Components.Count == 0)
        {
            IslandComponentsSummary.Text = "当前未发现任何已安装组件（灵动岛以空载兜底模式正常运行）";
            return;
        }

        int readyCount = catalog.Components.Count(c => c.Health == DynamicIslandComponentHealth.Ready);
        IslandComponentsSummary.Text = $"已发现 {catalog.Components.Count} 个可插拔组件，其中 {readyCount} 个就绪";

        var island = settings.ResolveDynamicIsland();
        foreach (var entry in catalog.Components)
        {
            var card = new Border { Style = (Style)RootGrid.Resources["SettingCard"] };
            var grid = new Grid { ColumnSpacing = 16 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var textStack = new StackPanel { Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            string statusTag = entry.Health switch
            {
                DynamicIslandComponentHealth.Ready => "就绪",
                DynamicIslandComponentHealth.Unavailable => "不可用（已降级）",
                DynamicIslandComponentHealth.Faulted => "已故障（已隔离）",
                _ => "未初始化",
            };

            textStack.Children.Add(new TextBlock
            {
                Text = $"{entry.DisplayName}  ·  {statusTag}",
                Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"],
                TextWrapping = TextWrapping.Wrap,
            });

            string subtitle = string.IsNullOrWhiteSpace(entry.HealthReason)
                ? entry.Description
                : $"{entry.Description}（{entry.HealthReason}）";
            textStack.Children.Add(new TextBlock
            {
                Text = subtitle,
                Style = (Style)Application.Current.Resources["CaptionTextBlockStyle"],
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorSecondaryBrush"],
                TextWrapping = TextWrapping.Wrap,
            });

            var toggle = new ToggleSwitch
            {
                IsOn = !island.IsComponentDisabled(entry.Id),
                VerticalAlignment = VerticalAlignment.Center,
            };
            AutomationProperties.SetName(toggle, $"启用组件 {entry.DisplayName}");
            string componentId = entry.Id;
            toggle.Toggled += (_, _) =>
            {
                if (IsSuppressed) return;
                bool enabled = toggle.IsOn;
                TryPersist(current => current.WithDynamicIsland(current.ResolveDynamicIsland().WithComponentEnabled(componentId, enabled)));
            };

            Grid.SetColumn(textStack, 0);
            Grid.SetColumn(toggle, 1);
            grid.Children.Add(textStack);
            grid.Children.Add(toggle);
            card.Child = grid;
            IslandComponentsPanel.Children.Add(card);
        }
    }

    private static DynamicIslandSettings CloneIsland(
        DynamicIslandSettings current,
        bool? enabled = null,
        IslandAvoidanceStrategy? strategy = null,
        IslandMaterialPreset? material = null,
        IslandAccentPreset? accent = null,
        bool? quietInFullscreen = null,
        bool? enableAltClickThrough = null,
        bool? useFallbackHotkey = null) => new()
    {
        Enabled = enabled ?? current.Enabled,
        AvoidanceStrategy = strategy ?? current.AvoidanceStrategy,
        Material = material ?? current.Material,
        Accent = accent ?? current.Accent,
        DwellThresholdMs = current.DwellThresholdMs,
        DockOffsetDip = current.DockOffsetDip,
        QuietInFullscreen = quietInFullscreen ?? current.QuietInFullscreen,
        EnableAltClickThrough = enableAltClickThrough ?? current.EnableAltClickThrough,
        UseFallbackHotkey = useFallbackHotkey ?? current.UseFallbackHotkey,
        DisabledComponentIds = [.. current.DisabledComponentIds],
    };
}
