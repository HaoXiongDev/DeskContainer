using System.Runtime.InteropServices;

namespace DeskContainer.Windows;

/// <summary>Shows a native tracking tooltip in the desktop surface's physical pixel coordinates.</summary>
public sealed unsafe class DesktopToolTip(nint owner) : IDisposable
{
    private const uint AddTool = 0x0432, TrackActivate = 0x0411, TrackPosition = 0x0412;
    private nint _window;
    private nint _text;
    internal nint Handle => _window;

    public void Show(string text, Win32.Point pointer, Win32.Rect workArea, uint dpi)
    {
        Hide();
        if (!Win32.InitializeToolTipControls()) return;
        const uint noActivateToolWindow = 0x080000A0, popupTooltip = 0x80000003;
        _window = Win32.CreateWindowEx(noActivateToolWindow, "tooltips_class32", "", popupTooltip, 0, 0, 0, 0,
            owner, 0, Win32.GetModuleHandle(null), 0);
        if (_window == 0) return;

        _text = Marshal.StringToHGlobalUni(text);
        const uint trackingAbsoluteTransparent = 0x01A0;
        // TOOLINFO v2 also works in hosts without a Common Controls v6 activation context.
        var tool = new ToolInfo { Size = (uint)sizeof(ToolInfo), Flags = trackingAbsoluteTransparent, Owner = owner, Id = 1, Text = _text };
        if (Win32.SendMessage(_window, AddTool, 0, (nint)(&tool)) == 0)
        {
            Hide();
            return;
        }
        Win32.SendMessage(_window, 0x0418, 0, Scale(420, dpi)); // TTM_SETMAXTIPWIDTH enables wrapped text.
        var offset = new Win32.Point(Scale(12, dpi), Scale(20, dpi));
        SetPosition(pointer.X + offset.X, pointer.Y + offset.Y);
        Win32.SendMessage(_window, TrackActivate, 1, (nint)(&tool));
        if (Win32.GetWindowRect(_window, out var bounds) == 0) return;

        // Keep the tooltip on the hovered monitor, including at the edge of a monitor with a negative origin.
        int x = Math.Clamp(pointer.X + offset.X, workArea.Left, Math.Max(workArea.Left, workArea.Right - bounds.Width));
        int y = pointer.Y + offset.Y + bounds.Height <= workArea.Bottom
            ? pointer.Y + offset.Y : Math.Max(workArea.Top, pointer.Y - offset.Y - bounds.Height);
        SetPosition(x, y);
    }

    private static int Scale(int dip, uint dpi) => (int)Math.Round(dip * dpi / 96d);

    private void SetPosition(int x, int y) =>
        Win32.SendMessage(_window, TrackPosition, 0, unchecked((nint)(uint)((y << 16) | (x & 0xFFFF))));

    public void Hide()
    {
        if (_window != 0)
        {
            Win32.DestroyWindow(_window);
            _window = 0;
        }
        if (_text != 0)
        {
            Marshal.FreeHGlobal(_text);
            _text = 0;
        }
    }

    public void Dispose() => Hide();

    [StructLayout(LayoutKind.Sequential)]
    private struct ToolInfo
    {
        public uint Size, Flags;
        public nint Owner;
        public nuint Id;
        public Win32.Rect Bounds;
        public nint Instance, Text, Parameter;
    }
}
