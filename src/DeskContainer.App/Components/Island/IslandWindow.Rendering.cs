using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App.Components;

internal sealed partial class IslandWindow
{
    private bool _light = DesktopAppearance.IsSystemLight();
    private Win32.Rect PlayBounds => Box(224, Footer + 10, 82, 32);
    private Win32.Rect ResetBounds => Box(312, Footer + 10, 58, 32);
    private Win32.Rect Box(int x, int y, int w, int h) => new(Px(x), Px(y), Px(w), Px(h));
    private uint Accent => _light ? 0xFF0067C0u : 0xFF60CDFFu;
    private uint Highlight => _light ? 0x0C000000u : 0x10FFFFFFu;
    private uint TextColor => _light ? 0xFF1A1A1Au : 0xFFFFFFFFu;
    private uint Secondary => _light ? 0x99000000u : 0xA6FFFFFFu;
    private string Countdown => $"{_seconds / 60:00}:{_seconds % 60:00}";

    private void Draw()
    {
        if (Form == IslandForm.Panel || _dropExpanded) DrawPanel();
        else if (Form == IslandForm.Pill) _compact.Draw(_width, _height, DrawCompact);
    }

    private void DrawPanel() => _panel.Draw(_width, _height, ink =>
    {
        if (_dropExpanded) DrawDrop(ink);
        else DrawShelf(ink);
    });

    private void Label(CompositionInk ink, string value, Win32.Rect bounds, int size, uint color,
        int weight = 400, bool center = false) =>
        ink.DrawText(value, bounds, Px(size), weight, color, centered: center, middle: true,
            family: OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe UI Variable Text" : "Segoe UI");

    private void Icon(CompositionInk ink, string glyph, Win32.Rect bounds, uint color, int size = 16) =>
        ink.DrawText(glyph, bounds, Px(size), 400, color, centered: true, middle: true,
            family: OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? "Segoe Fluent Icons" : "Segoe MDL2 Assets");

    private void DrawCompact(CompositionInk ink)
    {
        int top = Shell.Top;
        Win32.Rect Local(int x, int w) => new(Inset + Px(x), top, Px(w), Px(CompactHeight));
        ink.Fill(new(Inset + Px(12), top + Px(13), Px(3), Px(14)), Accent, Px(1.5));
        string title = Incoming ? (_over ? "松开以暂存" : "拖放文件到这里") :
            _feedback ?? (_seconds == 0 ? "专注已完成" : $"暂存区 · {_shelf.Items.Count} 项");
        Label(ink, title, Local(24, 146), 12, TextColor, 600);
        ink.Fill(new(Inset + Px(176), top + Px(14), 1, Px(12)), _light ? 0x26000000u : 0x26FFFFFFu);
        Label(ink, Countdown, Local(184, 50), 12, _timer.Running ? Accent : TextColor, 600, true);
        if (ShowHideArrow && _hover == Button.HideShelf)
            ink.Fill(new(Inset + Px(240), top + Px(6), Px(28), Px(28)), Highlight, Px(4));
        Icon(ink, ShowHideArrow ? "\uE70E" : "\uE70D", Local(244, 20), Secondary, 12);
    }

    private void DrawDrop(CompositionInk ink)
    {
        var bounds = DropBounds;
        Win32.Rect Local(int x, int y, int width, int height) =>
            new(bounds.Left + Px(x), bounds.Top + Px(y), Px(width), Px(height));
        var area = Local(10, 10, 320, 64);
        ink.Fill(area, (Accent & 0xFFFFFF) | (_light ? 0x10000000u : 0x14000000u), Px(4));
        ink.DashedBorder(area, Px(4), Px(1), Accent);
        var tile = Local(24, 24, 36, 36);
        ink.Fill(tile, (Accent & 0xFFFFFF) | 0x26000000, Px(4));
        Icon(ink, "\uE8A5", tile, Accent, 18);
        Label(ink, _over ? "松开以暂存" : "拖放文件到这里", Local(72, 20, 248, 22), 14, TextColor, 600);
        Label(ink, "仅记录文件路径，保留原文件位置", Local(72, 43, 248, 20), 12, Secondary);
    }

    private void DrawShelf(CompositionInk ink)
    {
        int count = _shelf.Items.Count;
        Icon(ink, "\uE77F", Box(14, 20, 18, 28), Accent);
        Label(ink, "暂存区", Box(40, 20, 45, 28), 13, TextColor, 600);
        var badge = Box(88, 25, count >= 100 ? 42 : 28, 18);
        ink.Fill(badge, _light ? 0x0F000000u : 0x1AFFFFFFu, Px(4));
        Label(ink, count.ToString(), badge, 11, TextColor, 600, true);
        if (_feedback != null) Label(ink, _feedback, Box(134, 20, 68, 28), 11, Secondary);
        else if (count > VisibleRows)
            Label(ink, $"{_offset + 1}–{_offset + RowCount}", Box(134, 20, 68, 28), 11, Secondary);

        if (_hover == Button.Clear) ink.Fill(ClearBounds, Highlight, Px(4));
        Label(ink, "清空", ClearBounds, 12, count == 0 ? (_light ? 0x66000000u : 0x66FFFFFFu) : Secondary, 500, true);
        if (_hover == Button.Collapse) ink.Fill(CollapseBounds, Highlight, Px(4));
        Icon(ink, "\uE70E", CollapseBounds, Secondary, 12);

        for (int i = 0; i < Math.Max(1, RowCount); i++)
        {
            var row = Row(i);
            uint fill = _light ? (_hoverRow == i ? 0xD9FFFFFFu : 0x8FFFFFFFu)
                               : (_hoverRow == i ? 0x13FFFFFFu : 0x0AFFFFFFu);
            ink.Fill(row, fill, Px(4));
            ink.Stroke(row, Px(4), 1, _light ? 0x0E000000u : 0x0EFFFFFFu);
            if (count == 0) Label(ink, "暂存区为空 · 拖入文件或复制文本即可添加", row, 12, Secondary, 400, true);
            else DrawItem(ink, i, _shelf.Items[_offset + i]);
        }
        DrawTimer(ink);
    }

    private void DrawItem(CompositionInk ink, int index, ShelfItem item)
    {
        int y = 62 + index * 52;
        string kind = item.IsFile ? _fileKinds.GetValueOrDefault(item.Value, "文件") : "文本";
        uint tint = kind == "路径失效" ? (_light ? 0xFFB72817u : 0xFFFF9988u) : Accent;
        if (_hoverRow == index) ink.Fill(Box(16, y + 15, 3, 16), Accent, Px(1.5));
        var tile = Box(26, y + 7, 32, 32);
        ink.Fill(tile, Highlight, Px(4));
        Icon(ink, kind switch { "文件夹" => "\uE8B7", "文本" => "\uE8D2", "路径失效" => "\uE7BA", _ => "\uE7C3" }, tile, tint);
        int textWidth = item.Current || item.IsFile ? 198 : 260;
        Label(ink, Title(item), Box(68, y + 4, textWidth, 20), 13, TextColor, 600);
        // Center a single label, or the pair when the current clipboard item is a file.
        if (item.Current) Label(ink, "当前复制", RowLabelBounds(index, item.IsFile ? -11 : 0), 11, Accent, 500, true);
        string detail = item.IsFile ? ParentLabel(item.Value) : $"{item.Value.Length} 字符";
        Label(ink, $"{(item.Manual ? "暂存" : "历史")} · {kind} · {detail}", Box(68, y + 24, textWidth, 18), 11,
            kind == "路径失效" ? tint : Secondary);
        if (item.IsFile)
        {
            var link = CopyPathBounds(index);
            if (_hoverRow == index && _hover == Button.CopyPath) ink.Fill(link, Highlight, Px(4));
            Label(ink, "复制路径", link, 11, Accent, 500, true);
        }
        if (_hoverRow == index && _hover == Button.Remove) ink.Fill(RemoveBounds(index), Highlight, Px(4));
        Icon(ink, "\uE711", RemoveBounds(index), Secondary, 12);
    }

    private void DrawTimer(CompositionInk ink)
    {
        int y = Footer;
        ink.Fill(Box(0, y, PanelWidth, 64), _light ? 0x08000000u : 0x38000000u);
        ink.Fill(new(0, Px(y), _width, 1), _light ? 0x10000000u : 0x13FFFFFFu);
        string status = _timer.Running ? "专注进行中" : _seconds == 0 ? "已完成" : _timer.HasActivity ? "已暂停" : "专注计时";
        Label(ink, Countdown, Box(14, y + 10, 68, 32), 20, TextColor, 600);
        Label(ink, status, Box(84, y + 13, 130, 30), 12, Secondary);
        uint primary = _light ? 0xFFFFFFFF : 0xFF001B2E;
        ink.Fill(PlayBounds, Accent, Px(4));
        if (_hover == Button.Play) ink.Fill(PlayBounds, 0x17000000, Px(4));
        Icon(ink, _timer.Running ? "\uE769" : "\uE768", Box(238, y + 10, 18, 32), primary, 12);
        Label(ink, _timer.Running ? "暂停" : _timer.HasActivity ? "继续" : "开始",
            Box(259, y + 10, 34, 32), 12, primary, 600, true);
        ink.Fill(ResetBounds, _light ? 0xB3FFFFFFu : 0x0FFFFFFFu, Px(4));
        ink.Stroke(ResetBounds, Px(4), 1, _light ? 0x18000000u : 0x15FFFFFFu);
        if (_hover == Button.Reset) ink.Fill(ResetBounds, Highlight, Px(4));
        Label(ink, "重置", ResetBounds, 12, TextColor, 500, true);
        var track = Box(14, y + 50, 356, 3);
        ink.Fill(track, _light ? 0x20000000u : 0x24FFFFFFu, Px(1.5));
        int progress = (IslandTimer.Duration - _seconds) * track.Width / IslandTimer.Duration;
        if (_timer.Running) progress = Math.Max(progress, Px(4));
        if (progress > 0) ink.Fill(new(track.Left, track.Top, progress, track.Height), Accent, Px(1.5));
    }

    private static string Title(ShelfItem item)
    {
        if (item.IsFile)
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Value));
            return name.Length == 0 ? item.Value : name;
        }
        string preview = item.Value[..Math.Min(160, item.Value.Length)].ReplaceLineEndings(" ").Replace('\t', ' ').Trim();
        return preview.Length == 0 ? "空白文本" : preview;
    }

    private static string ParentLabel(string path)
    {
        string? parent = Path.GetDirectoryName(path);
        string? name = Path.GetFileName(parent);
        return string.IsNullOrEmpty(name) ? parent ?? path : name;
    }

}
