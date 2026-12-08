using System.ComponentModel;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed partial class DockCanvas : IDisposable
{
    private Bitmap? _frame, _text;
    private readonly Dictionary<int, byte[]> _corners = [];
    private nint _font;
    private int _fontSize;

    public void Begin(int width, int height)
    {
        if (_frame is not { } frame || frame.Width != width || frame.Height != height)
        {
            var previous = _frame;
            _frame = new Bitmap(width, height);
            previous?.Dispose();
        }
        _frame.Pixels.Clear();
    }

    public void RoundRect(Win32.Rect rect, int radius, uint color,
        uint topRim = 0, uint bottomRim = 0, int rimWidth = 0)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        var frame = _frame!;
        int top = Math.Max(0, rect.Top);
        int left = Math.Max(0, rect.Left);
        int bottom = Math.Min(frame.Height, rect.Bottom);
        int right = Math.Min(frame.Width, rect.Right);
        radius = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
        int innerRadius = Math.Max(0, radius - rimWidth);
        byte[] outerCorner = Corner(radius);
        byte[] innerCorner = Corner(innerRadius);
        uint fill = Premultiply(color);
        uint topEdge = Premultiply(topRim);
        uint bottomEdge = Premultiply(bottomRim);
        var pixels = frame.Pixels;
        for (int y = top; y < bottom; y++)
        {
            int distanceY = Math.Min(y - rect.Top, rect.Bottom - y - 1);
            int edgePosition = (y - rect.Top) * 255 / rect.Height;
            uint edge = LayeredGroupSurface.BlendCoverage(topEdge, 255 - edgePosition, bottomEdge, edgePosition);
            var row = pixels.Slice(y * frame.Width, frame.Width);
            for (int x = left; x < right; x++)
            {
                int distanceX = Math.Min(x - rect.Left, rect.Right - x - 1);
                int outer = Coverage(outerCorner, radius, distanceX, distanceY);
                int inner = Coverage(innerCorner, innerRadius, distanceX - rimWidth, distanceY - rimWidth);
                uint front = inner == 255 ? fill :
                    LayeredGroupSurface.BlendCoverage(fill, inner, edge, Math.Max(0, outer - inner));
                row[x] = Over(front, row[x]);
            }
        }
    }

    private byte[] Corner(int radius)
    {
        if (!_corners.TryGetValue(radius, out var pixels))
            _corners[radius] = pixels = LayeredGroupSurface.BuildCornerCoverage(radius);
        return pixels;
    }

    private static int Coverage(byte[] corner, int radius, int x, int y) =>
        x < 0 || y < 0 ? 0 : x >= radius || y >= radius ? 255 : corner[y * radius + x];

    public void Shadow(Win32.Rect rect, int radius, int spread)
    {
        var frame = _frame!;
        var pixels = frame.Pixels;
        int left = Math.Max(0, rect.Left - spread);
        int right = Math.Min(frame.Width, rect.Right + spread);
        int top = Math.Max(0, rect.Top - spread);
        int bottom = Math.Min(frame.Height, rect.Bottom + spread);
        for (int y = top; y < bottom; y++)
        {
            var row = pixels.Slice(y * frame.Width, frame.Width);
            double dy = Math.Max(rect.Top + radius - y - 0.5, y + 0.5 - (rect.Bottom - radius));
            for (int x = left; x < right; x++)
            {
                double dx = Math.Max(rect.Left + radius - x - 0.5, x + 0.5 - (rect.Right - radius));
                double distance = (dx > 0 && dy > 0 ? Math.Sqrt(dx * dx + dy * dy) : Math.Max(dx, dy)) - radius;
                double strength = Math.Clamp(1 - distance / spread, 0, 1);
                uint alpha = (uint)Math.Round(57 * strength * strength);
                row[x] = Over(alpha << 24, row[x]);
            }
        }
    }

    public void Text(string value, Win32.Rect bounds, int fontSize, uint color)
    {
        var frame = _frame!;
        if (bounds.Width < 1 || bounds.Height < 1) return;
        if (_text is null || _text.Width < bounds.Width || _text.Height < bounds.Height)
        {
            var previous = _text;
            _text = new Bitmap(Math.Max(bounds.Width, 320), Math.Max(bounds.Height, 40));
            previous?.Dispose();
        }
        if (_font == 0 || fontSize != _fontSize)
        {
            if (_font != 0) Win32.DeleteObject(_font);
            _font = Win32.CreateFont(-fontSize, 0, 0, 0, 500, 0, 0, 0, 1, 0, 0, 4, 0, "Segoe UI");
            _fontSize = fontSize;
        }

        var text = _text;
        text.Pixels.Clear();
        nint previousFont = _font == 0 ? 0 : Win32.SelectObject(text.Dc, _font);
        Win32.SetBkMode(text.Dc, 1);
        Win32.SetTextColor(text.Dc, 0xffffff);
        var layout = new Win32.Rect(0, 0, bounds.Width, bounds.Height);
        Win32.DrawText(text.Dc, value, value.Length, ref layout, 0x8825); // center, single line, ellipsis, no prefix
        if (previousFont != 0) Win32.SelectObject(text.Dc, previousFont);
        Win32.GdiFlush();

        var source = text.Pixels;
        var destination = frame.Pixels;
        for (int y = Math.Max(0, -bounds.Top); y < Math.Min(bounds.Height, frame.Height - bounds.Top); y++)
        {
            for (int x = Math.Max(0, -bounds.Left); x < Math.Min(bounds.Width, frame.Width - bounds.Left); x++)
            {
                uint coverage = source[y * text.Width + x] & 0xff;
                if (coverage == 0) continue;
                int position = (bounds.Top + y) * frame.Width + bounds.Left + x;
                uint front = Premultiply(color & 0xffffff | (coverage << 24));
                destination[position] = Over(front, destination[position]);
            }
        }
    }

    public bool Present(nint window, Win32.Point origin) =>
        Win32.PresentArgbWindow(window, _frame!.Dc, _frame.Width, _frame.Height, origin);

    private static uint Premultiply(uint color)
    {
        uint alpha = color >> 24;
        return (color & 0xff000000) |
            ((color >> 16 & 0xff) * alpha / 255 << 16) |
            ((color >> 8 & 0xff) * alpha / 255 << 8) |
            (color & 0xff) * alpha / 255;
    }

    private static uint Over(uint front, uint back)
    {
        if (front == 0) return back;
        if (back == 0 || front >= 0xff000000) return front;
        uint remaining = 255 - (front >> 24);
        return front + ((back >> 24) * remaining / 255 << 24) +
            ((back >> 16 & 0xff) * remaining / 255 << 16) +
            ((back >> 8 & 0xff) * remaining / 255 << 8) +
            (back & 0xff) * remaining / 255;
    }

    public void Dispose()
    {
        _frame?.Dispose();
        _text?.Dispose();
        if (_font != 0) Win32.DeleteObject(_font);
    }

    private sealed unsafe class Bitmap : IDisposable
    {
        private readonly nint _bitmap, _previous, _bits;
        public nint Dc { get; }
        public int Width { get; }
        public int Height { get; }
        public Span<uint> Pixels => new((void*)_bits, Width * Height);

        public Bitmap(int width, int height)
        {
            Width = width;
            Height = height;
            Dc = Win32.CreateCompatibleDc(0);
            if (Dc == 0) throw new Win32Exception("无法创建 Dock 绘图上下文。");
            _bitmap = Win32.CreateArgbBitmap(Dc, width, height, out _bits);
            if (_bitmap != 0) _previous = Win32.SelectObject(Dc, _bitmap);
            if (_bitmap != 0 && _previous != 0 && _previous != -1) return;
            if (_bitmap != 0) Win32.DeleteObject(_bitmap);
            Win32.DeleteDc(Dc);
            throw new Win32Exception("无法创建 Dock 位图。");
        }

        public void Dispose()
        {
            Win32.SelectObject(Dc, _previous);
            Win32.DeleteObject(_bitmap);
            Win32.DeleteDc(Dc);
        }
    }
}
