using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Microsoft.Win32;

namespace DeskContainer.Windows;

public static class GroupTitleDialog
{
    public const int MaximumLength = 128;

    public static string? Show(string initialTitle, bool light, Win32.Rect? anchor = null)
    {
        DesktopRendering.Initialize();
        Win32.GetCursorPos(out var cursor);
        var monitorPoint = anchor is { } rect
            ? new Win32.Point(rect.Left + rect.Width / 2, rect.Top + rect.Height / 2)
            : cursor;
        var monitor = DesktopCoordinates.GetMonitorAtPoint(monitorPoint) ?? DesktopCoordinates.GetMonitorAtCursor();
        uint dpi = monitor?.Dpi ?? 96;
        var workArea = monitor?.WorkArea ?? new Win32.Rect(0, 0,
            Math.Max(800, Win32.GetSystemMetrics(0)), Math.Max(600, Win32.GetSystemMetrics(1)));
        var bounds = ComputeBounds(anchor, cursor, workArea, dpi);
        var palette = CreatePalette(light, ReadSystemAccentPalette());
        var input = new TextBox { Text = initialTitle, MaxLength = MaximumLength };
        var confirm = new Button
        {
            Content = "✓",
            IsDefault = true,
            IsEnabled = !string.IsNullOrWhiteSpace(initialTitle),
            Background = CompositionInk.Brush(palette.Accent),
            Foreground = CompositionInk.Brush(palette.AccentGlyph),
        };
        var cancel = new Button { Content = "✕", IsCancel = true };
        Avalonia.Automation.AutomationProperties.SetName(confirm, "保存");
        Avalonia.Automation.AutomationProperties.SetName(cancel, "取消");
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), ColumnSpacing = 6 };
        Grid.SetColumn(confirm, 1);
        Grid.SetColumn(cancel, 2);
        row.Children.AddRange([input, confirm, cancel]);
        var popup = new Window
        {
            Title = "重命名分组",
            Position = new PixelPoint(bounds.Left, bounds.Top),
            Width = bounds.Width * 96d / dpi,
            Height = bounds.Height * 96d / dpi,
            WindowDecorations = WindowDecorations.None,
            ShowInTaskbar = false,
            CanResize = false,
            Topmost = true,
            Background = Brushes.Transparent,
            RequestedThemeVariant = light ? ThemeVariant.Light : ThemeVariant.Dark,
            TransparencyLevelHint = [WindowTransparencyLevel.Transparent],
            Content = new Border
            {
                Background = CompositionInk.Brush(palette.FallbackSurface),
                BorderBrush = CompositionInk.Brush(palette.FallbackBorder),
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(9),
                Child = row,
            },
        };

        string? title = null;
        using var closed = new CancellationTokenSource();
        popup.Closed += (_, _) => closed.Cancel();
        popup.Opened += (_, _) =>
        {
            input.Focus();
            input.SelectAll();
        };
        popup.Deactivated += (_, _) => popup.Close();
        confirm.Click += (_, _) =>
        {
            if (input.Text?.Trim() is not { Length: > 0 } text) return;
            title = text;
            popup.Close();
        };
        cancel.Click += (_, _) => popup.Close();
        input.TextChanged += (_, _) => confirm.IsEnabled = !string.IsNullOrWhiteSpace(input.Text);
        popup.Show();
        try { Dispatcher.UIThread.MainLoop(closed.Token); }
        finally { if (popup.IsVisible) popup.Close(); }
        return title;
    }

    internal static Win32.Rect ComputeBounds(Win32.Rect? anchor, Win32.Point fallbackCursor, Win32.Rect workArea, uint dpi)
    {
        int margin = Scale(12, dpi);
        int gap = Scale(6, dpi);
        int height = Scale(56, dpi);
        int maxAvailableWidth = Math.Max(Scale(240, dpi), workArea.Width - 2 * margin);
        int desiredWidth = anchor is { } rect
            ? Math.Clamp(rect.Width, Scale(296, dpi), Scale(360, dpi))
            : Scale(312, dpi);
        int width = Math.Min(desiredWidth, maxAvailableWidth);

        int x;
        int y;
        if (anchor is { } anchorRect)
        {
            x = anchorRect.Width >= width
                ? anchorRect.Left
                : anchorRect.Left + (anchorRect.Width - width) / 2;
            y = anchorRect.Bottom + gap;
            if (y + height > workArea.Bottom - margin)
            {
                y = anchorRect.Top - gap - height;
            }
        }
        else
        {
            x = fallbackCursor.X - width / 2;
            y = fallbackCursor.Y - height / 2;
        }

        int minX = workArea.Left + margin;
        int maxX = Math.Max(minX, workArea.Right - margin - width);
        int minY = workArea.Top + margin;
        int maxY = Math.Max(minY, workArea.Bottom - margin - height);
        return new Win32.Rect(Math.Clamp(x, minX, maxX), Math.Clamp(y, minY, maxY), width, height);
    }

    internal static DialogPalette CreatePalette(bool light, ReadOnlySpan<byte> accentPalette)
    {
        // WinUI AccentButtonStyle uses SystemAccentColorDark1 in Light and Light2 in Dark.
        // Explorer's AccentPalette stores each entry as four bytes, in RGB order.
        int offset = (light ? 4 : 1) * 4;
        uint accent = accentPalette.Length >= offset + 3
            ? 0xFF000000u | ((uint)accentPalette[offset] << 16) | ((uint)accentPalette[offset + 1] << 8) | accentPalette[offset + 2]
            : light ? 0xFF005FB8u : 0xFF60CDFFu;
        uint accentRgb = accent & 0x00FFFFFFu;
        uint accentHover = 0xE6000000u | accentRgb;
        uint accentPressed = 0xCC000000u | accentRgb;

        return light
            ? new DialogPalette(
                FallbackSurface: 0xFFF9F9F9u,
                FallbackBorder: 0x24000000u,
                InputFill: 0xFFFFFFFFu,
                InputColorRef: 0x00FFFFFFu,
                TextColorRef: 0x001A1A1Au,
                InputBorder: 0x1A000000u,
                InputBottomRest: 0x45000000u,
                Accent: accent,
                AccentHover: accentHover,
                AccentPressed: accentPressed,
                AccentGlyph: 0xFFFFFFFFu,
                AccentGlyphPressed: 0xB3FFFFFFu,
                DisabledFill: 0x37000000u,
                DisabledGlyph: 0xFFFFFFFFu,
                GhostRest: 0xB3FFFFFFu,
                GhostHover: 0x80F9F9F9u,
                GhostPressed: 0x4DF9F9F9u,
                GhostBorder: 0x0F000000u,
                GhostGlyph: 0xE4000000u,
                GhostGlyphPressed: 0x9E000000u,
                FocusRing: 0xCC000000u,
                ErrorAccent: 0xFFC42B1Cu)
            : new DialogPalette(
                FallbackSurface: 0xFF2B2B2Bu,
                FallbackBorder: 0x22FFFFFFu,
                InputFill: 0xFF1F1F1Fu,
                InputColorRef: 0x001F1F1Fu,
                TextColorRef: 0x00F5F5F5u,
                InputBorder: 0x1CFFFFFFu,
                InputBottomRest: 0x48FFFFFFu,
                Accent: accent,
                AccentHover: accentHover,
                AccentPressed: accentPressed,
                AccentGlyph: 0xFF000000u,
                AccentGlyphPressed: 0x80000000u,
                DisabledFill: 0x28FFFFFFu,
                DisabledGlyph: 0x87FFFFFFu,
                GhostRest: 0x0FFFFFFFu,
                GhostHover: 0x15FFFFFFu,
                GhostPressed: 0x08FFFFFFu,
                GhostBorder: 0x12FFFFFFu,
                GhostGlyph: 0xFFFFFFFFu,
                GhostGlyphPressed: 0xC5FFFFFFu,
                FocusRing: 0xD8FFFFFFu,
                ErrorAccent: 0xFFFF99A4u);
    }

    private static byte[] ReadSystemAccentPalette()
    {
        try
        {
            return Registry.GetValue(
                @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Explorer\Accent",
                "AccentPalette", null) as byte[] ?? [];
        }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            return [];
        }
    }

    private static int Scale(int dip, uint dpi) => (int)Math.Round(dip * dpi / 96d);

    internal static uint LerpColor(uint from, uint to, float amount)
    {
        float t = Math.Clamp(amount, 0f, 1f);
        return (Mix(24) << 24) | (Mix(16) << 16) | (Mix(8) << 8) | Mix(0);

        uint Mix(int shift)
        {
            int start = (byte)(from >> shift);
            int end = (byte)(to >> shift);
            return (uint)MathF.Round(start + (end - start) * t);
        }
    }

    internal readonly record struct DialogPalette(
        uint FallbackSurface,
        uint FallbackBorder,
        uint InputFill,
        uint InputColorRef,
        uint TextColorRef,
        uint InputBorder,
        uint InputBottomRest,
        uint Accent,
        uint AccentHover,
        uint AccentPressed,
        uint AccentGlyph,
        uint AccentGlyphPressed,
        uint DisabledFill,
        uint DisabledGlyph,
        uint GhostRest,
        uint GhostHover,
        uint GhostPressed,
        uint GhostBorder,
        uint GhostGlyph,
        uint GhostGlyphPressed,
        uint FocusRing,
        uint ErrorAccent);

}
