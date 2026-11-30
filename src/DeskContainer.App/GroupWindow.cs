using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed class GroupWindow : IDisposable
{
    private readonly ApplicationHost _host;
    private readonly NativeWindow _window;
    private Win32.Rect _beforeDrag;
    public DesktopGroup Group { get; }
    public nint Handle => _window.Handle;
    public Win32.Rect Bounds { get { Win32.GetWindowRect(Handle, out var rectangle); return rectangle; } }
    private int Scale(double value) => (int)Math.Round(value * Math.Max(96, Win32.GetDpiForWindow(Handle)) / 96);

    public GroupWindow(ApplicationHost host, DesktopGroup group, Win32.Rect bounds)
    {
        _host = host;
        Group = group;
        _window = new NativeWindow(group.Title, 0x80040000, 0x08000080, bounds, host.Handle, Procedure);
        Win32.SetWindowPos(Handle, 0, 0, 0, 0, 0, 0x37);
        UpdateRegion();
        Win32.ShowWindow(Handle, 4);
    }

    public void SetBounds(Win32.Rect bounds)
    {
        Win32.SetWindowPos(Handle, 0, bounds.Left, bounds.Top, bounds.Width, bounds.Height, 0x14);
        UpdateRegion();
    }

    public Win32.Rect Content
    {
        get
        {
            var bounds = Bounds;
            int inset = Scale(16);
            return new(bounds.Left + inset, bounds.Top + Scale(48), bounds.Width - inset * 2, bounds.Height - Scale(64));
        }
    }

    public void PlaceAboveDesktop(nint desktop)
    {
        if (Win32.IsWindow(desktop) == 0) return;
        nint previous = Win32.GetWindow(desktop, 3); // GW_HWNDPREV
        if (previous == Handle) return;
        Win32.SetWindowPos(Handle, previous, 0, 0, 0, 0, 0x13);
        Win32.ShowWindow(Handle, 4);
    }

    private unsafe void UpdateRegion()
    {
        Win32.GetClientRect(Handle, out var rect);
        nint outer = Win32.CreateRectRgn(0, 0, rect.Width, rect.Height);
        nint inner = Win32.CreateRectRgn(Scale(5), Scale(36), rect.Width - Scale(5), rect.Height - Scale(5));
        if (outer == 0 || inner == 0) throw new InvalidOperationException("无法创建分组窗口区域。");
        try
        {
            if (Win32.CombineRgn(outer, outer, inner, 4) == 0 || Win32.SetWindowRgn(Handle, outer, 1) == 0)
                throw new InvalidOperationException("无法设置分组窗口区域。");
            outer = 0; // Windows owns the region after SetWindowRgn succeeds.
        }
        finally { Win32.DeleteObject(inner); if (outer != 0) Win32.DeleteObject(outer); }
    }

    private unsafe nint? Procedure(uint message, nuint wp, nint lp)
    {
        switch (message)
        {
            case 0x0083: return 0; // WM_NCCALCSIZE, retain sizing behavior with a custom frame.
            case 0x000F:
                nint dc = Win32.BeginPaint(Handle, out var paint);
                try
                {
                    Win32.GetClientRect(Handle, out var rect);
                    nint brush = Win32.CreateSolidBrush(0x413527);
                    Win32.FillRect(dc, in rect, brush);
                    Win32.DeleteObject(brush);
                    nint font = Win32.CreateFont(-Scale(14), 0, 0, 0, 500, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI");
                    nint previous = Win32.SelectObject(dc, font);
                    Win32.SetBkMode(dc, 1);
                    Win32.SetTextColor(dc, 0xF4F1EA);
                    var title = new Win32.Rect(Scale(12), 0, rect.Width - Scale(24), Scale(36));
                    Win32.DrawText(dc, Group.Title + (_host.Busy ? "  ·  处理中" : ""), -1, ref title, 0x8024);
                    Win32.SelectObject(dc, previous);
                    Win32.DeleteObject(font);
                }
                finally { Win32.EndPaint(Handle, in paint); }
                return 0;
            case 0x0084: // WM_NCHITTEST, signed screen coordinates
                if (_host.Busy || _host.ReadOnly) return 1;
                var bounds = Bounds;
                int x = unchecked((short)(long)lp) - bounds.Left;
                int y = unchecked((short)((long)lp >> 16)) - bounds.Top;
                int edge = Scale(7);
                if (x < edge) return y < edge ? 13 : y >= bounds.Height - edge ? 16 : 10;
                if (x >= bounds.Width - edge) return y < edge ? 14 : y >= bounds.Height - edge ? 17 : 11;
                if (y < edge) return 12;
                if (y >= bounds.Height - edge) return 15;
                return 2; // HTCAPTION
            case 0x0024:
                var limits = (Win32.MinMaxInfo*)lp;
                limits->MinTrack = new(Scale(180), Scale(140));
                return 0;
            case 0x0231: _beforeDrag = Bounds; return 0;
            case 0x0232: _host.MoveGroup(this, _beforeDrag); return 0;
            case 0x0005: UpdateRegion(); return 0;
            case 0x02E0: SetBounds(*(Win32.Rect*)lp); return 0;
            case 0x00A4:
            case 0x007B: _host.ShowMenu(this); return 0;
            case 0x0021: return 3; // MA_NOACTIVATE
            case 0x0010: return 0;
        }
        return null;
    }

    public void Invalidate() => Win32.InvalidateRect(Handle, 0, 1);
    public void Dispose() => _window.Dispose();
}
