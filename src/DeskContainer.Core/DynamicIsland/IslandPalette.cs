namespace DeskContainer.Core.DynamicIsland;

public enum IslandMaterialPreset
{
    FollowSystem,
    DarkAcrylic,
    LightAcrylic,
    MicaAlt,
}

public enum IslandAccentPreset
{
    FollowSystem,
    Blue,
    Purple,
    Pink,
}

public sealed record IslandThemeTokens(
    bool IsLight,
    bool UseMica,
    bool HighContrast,
    uint SurfaceTintArgb,
    uint SurfaceFallbackArgb,
    uint BorderArgb,
    uint TopHighlightArgb,
    uint OuterShadowArgb,
    uint TextPrimaryArgb,
    uint TextSecondaryArgb,
    uint TextTertiaryArgb,
    uint SubtleFillArgb,
    uint SubtleHoverArgb,
    uint SubtleActiveArgb,
    uint ControlBorderArgb,
    uint DividerArgb,
    uint SliderTrackArgb,
    uint GripIdleArgb,
    uint AccentArgb,
    uint AccentHoverArgb,
    uint AccentTextArgb,
    uint AccentSoftArgb);

public static class IslandPalette
{
    public static IslandThemeTokens Resolve(
        IslandMaterialPreset material,
        IslandAccentPreset accent,
        bool systemIsLight,
        bool reducedTransparency,
        bool highContrast,
        uint? systemAccentArgb = null)
    {
        var effectiveMaterial = material == IslandMaterialPreset.FollowSystem
            ? (systemIsLight ? IslandMaterialPreset.LightAcrylic : IslandMaterialPreset.DarkAcrylic)
            : material;

        bool isLight = effectiveMaterial == IslandMaterialPreset.LightAcrylic;
        bool useMica = effectiveMaterial == IslandMaterialPreset.MicaAlt;

        var (accentColor, accentHover, accentText, accentSoft) = ResolveAccent(accent, isLight, systemAccentArgb);

        if (highContrast)
        {
            return new IslandThemeTokens(
                IsLight: isLight,
                UseMica: false,
                HighContrast: true,
                SurfaceTintArgb: isLight ? 0xFFF8F9FAu : 0xFF141414u,
                SurfaceFallbackArgb: isLight ? 0xFFF8F9FAu : 0xFF141414u,
                BorderArgb: isLight ? 0xFF111111u : 0xFFFFFFFFu,
                TopHighlightArgb: isLight ? 0xFFFFFFFFu : 0x66FFFFFFu,
                OuterShadowArgb: 0x99000000u,
                TextPrimaryArgb: isLight ? 0xFF000000u : 0xFFFFFFFFu,
                TextSecondaryArgb: isLight ? 0xFF222222u : 0xFFE5E5E5u,
                TextTertiaryArgb: isLight ? 0xFF444444u : 0xFFBFBFBFu,
                SubtleFillArgb: isLight ? 0x1A000000u : 0x24FFFFFFu,
                SubtleHoverArgb: isLight ? 0x2A000000u : 0x36FFFFFFu,
                SubtleActiveArgb: isLight ? 0x10000000u : 0x16FFFFFFu,
                ControlBorderArgb: isLight ? 0xAA000000u : 0xAAFFFFFFu,
                DividerArgb: isLight ? 0x66000000u : 0x66FFFFFFu,
                SliderTrackArgb: isLight ? 0x55000000u : 0x66FFFFFFu,
                GripIdleArgb: isLight ? 0xCC000000u : 0xCCFFFFFFu,
                AccentArgb: accentColor,
                AccentHoverArgb: accentHover,
                AccentTextArgb: accentText,
                AccentSoftArgb: accentSoft);
        }

        if (isLight)
        {
            return new IslandThemeTokens(
                IsLight: true,
                UseMica: false,
                HighContrast: false,
                SurfaceTintArgb: reducedTransparency ? 0xF7F7F9FCu : 0xD6F7F9FCu,
                SurfaceFallbackArgb: 0xF2F7F9FCu,
                BorderArgb: 0x14000000u,
                TopHighlightArgb: 0xE0FFFFFFu,
                OuterShadowArgb: 0x240F172Au,
                TextPrimaryArgb: 0xF00F1419u,
                TextSecondaryArgb: 0xA60F1419u,
                TextTertiaryArgb: 0x750F1419u,
                SubtleFillArgb: 0x0B000000u,
                SubtleHoverArgb: 0x13000000u,
                SubtleActiveArgb: 0x07000000u,
                ControlBorderArgb: 0x14000000u,
                DividerArgb: 0x14000000u,
                SliderTrackArgb: 0x29000000u,
                GripIdleArgb: 0x47000000u,
                AccentArgb: accentColor,
                AccentHoverArgb: accentHover,
                AccentTextArgb: accentText,
                AccentSoftArgb: accentSoft);
        }

        if (useMica)
        {
            return new IslandThemeTokens(
                IsLight: false,
                UseMica: true,
                HighContrast: false,
                SurfaceTintArgb: reducedTransparency ? 0xFA1E2026u : 0xF21E2026u,
                SurfaceFallbackArgb: 0xF51E2026u,
                BorderArgb: 0x24FFFFFFu,
                TopHighlightArgb: 0x33FFFFFFu,
                OuterShadowArgb: 0x8A000000u,
                TextPrimaryArgb: 0xFFFFFFFFu,
                TextSecondaryArgb: 0xCCFFFFFFu,
                TextTertiaryArgb: 0x8FFFFFFFu,
                SubtleFillArgb: 0x14FFFFFFu,
                SubtleHoverArgb: 0x21FFFFFFu,
                SubtleActiveArgb: 0x0DFFFFFFu,
                ControlBorderArgb: 0x21FFFFFFu,
                DividerArgb: 0x1FFFFFFFu,
                SliderTrackArgb: 0x47FFFFFFu,
                GripIdleArgb: 0x73FFFFFFu,
                AccentArgb: accentColor,
                AccentHoverArgb: accentHover,
                AccentTextArgb: accentText,
                AccentSoftArgb: accentSoft);
        }

        return new IslandThemeTokens(
            IsLight: false,
            UseMica: false,
            HighContrast: false,
            SurfaceTintArgb: reducedTransparency ? 0xFF202024u : 0xC7202024u,
            SurfaceFallbackArgb: 0xEB202020u,
            BorderArgb: 0x17FFFFFFu,
            TopHighlightArgb: 0x2EFFFFFFu,
            OuterShadowArgb: 0x70000000u,
            TextPrimaryArgb: 0xF5FFFFFFu,
            TextSecondaryArgb: 0xB3FFFFFFu,
            TextTertiaryArgb: 0x7AFFFFFFu,
            SubtleFillArgb: 0x0EFFFFFFu,
            SubtleHoverArgb: 0x18FFFFFFu,
            SubtleActiveArgb: 0x09FFFFFFu,
            ControlBorderArgb: 0x16FFFFFFu,
            DividerArgb: 0x16FFFFFFu,
            SliderTrackArgb: 0x38FFFFFFu,
            GripIdleArgb: 0x57FFFFFFu,
            AccentArgb: accentColor,
            AccentHoverArgb: accentHover,
            AccentTextArgb: accentText,
            AccentSoftArgb: accentSoft);
    }

    private static (uint Accent, uint Hover, uint Text, uint Soft) ResolveAccent(
        IslandAccentPreset preset,
        bool isLight,
        uint? systemAccentArgb)
    {
        if (preset == IslandAccentPreset.FollowSystem && systemAccentArgb is { } sys && (sys & 0x00FFFFFFu) != 0)
        {
            uint opaque = 0xFF000000u | (sys & 0x00FFFFFFu);
            byte r = (byte)((opaque >> 16) & 0xFF);
            byte g = (byte)((opaque >> 8) & 0xFF);
            byte b = (byte)(opaque & 0xFF);
            double luminance = (0.299 * r + 0.587 * g + 0.114 * b) / 255.0;
            uint text = luminance > 0.6 ? 0xFF001F2Eu : 0xFFFFFFFFu;
            uint hover = 0xFF000000u |
                ((uint)Math.Min(255, r + 18) << 16) |
                ((uint)Math.Min(255, g + 18) << 8) |
                (uint)Math.Min(255, b + 18);
            uint soft = 0x26000000u | (sys & 0x00FFFFFFu);
            return (opaque, hover, text, soft);
        }

        return (preset, isLight) switch
        {
            (IslandAccentPreset.Purple, false) => (0xFFC299FFu, 0xFFD1B2FFu, 0xFF1F0A3Du, 0x29C299FFu),
            (IslandAccentPreset.Purple, true) => (0xFF6B21A8u, 0xFF581C87u, 0xFFFFFFFFu, 0x1F6B21A8u),
            (IslandAccentPreset.Pink, false) => (0xFFFF99B8u, 0xFFFFB2C9u, 0xFF3A0A1Bu, 0x29FF99B8u),
            (IslandAccentPreset.Pink, true) => (0xFFBE185Du, 0xFF9D174Du, 0xFFFFFFFFu, 0x1FBE185Du),
            (_, true) => (0xFF0067C0u, 0xFF005A9Eu, 0xFFFFFFFFu, 0x1F0067C0u),
            _ => (0xFF60CDFFu, 0xFF7AD6FFu, 0xFF001F2Eu, 0x2660CDFFu),
        };
    }
}
