using DeskContainer.Windows;

namespace DeskContainer.App.Components;

internal sealed partial class IslandWindow
{
    private bool ShowHideArrow => !Incoming && Form == IslandForm.Pill && _interaction.HasFiles;
    private Win32.Rect ArrowBounds => new(Shell.Right - Px(40), Shell.Top, Px(40), Shell.Height);
    private Win32.Rect Zone => Incoming ? ApproachZone : Form switch
    {
        IslandForm.Sliver => new((_width - Px(192)) / 2, 0, Px(192), 3),
        // Keep the hide button out of the dwell zone, but inside the leave margin.
        IslandForm.Pill when ShowHideArrow => new(Shell.Left, Shell.Top, ArrowBounds.Left - Shell.Left, Shell.Height),
        _ => Shell
    };
    private static bool Contains(Win32.Rect r, int x, int y) =>
        x >= r.Left && x < r.Right && y >= r.Top && y < r.Bottom;

    private void Watch()
    {
        _window.SetPassThrough(Form == IslandForm.Sliver);
        var r = Zone;
        Win32.GetCursorPos(out var p);
        _input?.WatchZone(_window.Handle, ZoneChanged, new(_x + r.Left, _y + r.Top, r.Width, r.Height),
            Contains(r, p.X - _x, p.Y - _y));
        Observe();
    }

    private void Observe(bool? crossing = null)
    {
        if (Incoming || _outgoing || _hidden || Win32.GetCursorPos(out var p) == 0) return;
        int x = p.X - _x, y = p.Y - _y;
        // A low-level mouse hook can run before GetCursorPos reflects that event.
        bool hit = crossing ?? Contains(Zone, x, y);
        int pad = Px(12);
        var r = Shell;
        bool near = x >= r.Left - pad && x < r.Right + pad && y >= 0 && y < r.Bottom + pad;
        bool held = _pressed != Button.None || ButtonHeld(DesktopMouse.LeftButton) || ButtonHeld(DesktopMouse.RightButton);
        var before = Form;
        bool dwelling = _interaction.Dwelling;
        _interaction.Update(Environment.TickCount64, hit, near || _pressed != Button.None, held);
        if (before != Form)
        {
            Transition();
            return;
        }
        if (Form == IslandForm.Sliver && dwelling != _interaction.Dwelling) Glow(_interaction.Dwelling);
        // Recheck the gap between the physical edge and the floating pill, and the leave margin.
        if (crossing.HasValue || _interaction.Pending)
            Win32.SetTimer(_window.Handle, InteractionTimer, 20, 0);
        else if (_input == null || (!hit && near && Form != IslandForm.Sliver))
            Win32.SetTimer(_window.Handle, InteractionTimer, 60, 0);
        else
            Win32.KillTimer(_window.Handle, InteractionTimer);
    }

    private Button Hit(nint lp)
    {
        int x = (short)lp, y = (short)(lp >> 16);
        if (Form == IslandForm.Sliver || !Contains(Shell, x, y)) return Button.None;
        // A dwell may have opened the panel just before the click intended for the pill.
        if (Form == IslandForm.Pill)
            return ShowHideArrow && Contains(ArrowBounds, x, y) ? Button.HideShelf : Button.Pill;
        int row = RowAt(lp);
        if (row >= 0)
        {
            if (Contains(RemoveBounds(row), x, y)) return Button.Remove;
            if (Contains(CopyPathBounds(row), x, y)) return Button.CopyPath;
            return Button.Item;
        }
        if (Contains(CollapseBounds, x, y)) return Button.Collapse;
        if (_shelf.Items.Count != 0 && Contains(ClearBounds, x, y)) return Button.Clear;
        if (Contains(PlayBounds, x, y)) return Button.Play;
        if (Contains(ResetBounds, x, y)) return Button.Reset;
        return Button.None;
    }

    private nint? Procedure(uint message, nuint wp, nint lp)
    {
        if (_disposed || _window is null) return null;
        switch (message)
        {
            case DragStarted:
                BeginIncoming();
                return 0;
            case DragEnded:
                FinishIncoming();
                return 0;
            case 0x20A when Form == IslandForm.Panel:
                Scroll((short)(wp >> 16));
                return 0;
            case 0x21: return 3; // MA_NOACTIVATE
            case 0x84 when Form == IslandForm.Sliver: return -1;
            case 0x10: return 0;
            case 0x1A when DesktopAppearance.IsImmersiveColorSetChange(lp):
                // The host updates the theme without resetting the current interaction.
                return 0;
            case 0x7E:
            case 0x2E0:
            case 0x1A:
                CheckScene(true);
                return 0;
            case 0x113:
                if (wp == SceneTimer) RefreshScene();
                if (wp == DragTimer && Incoming)
                {
                    if (!ButtonHeld(_dragButton) || Win32.GetAsyncKeyState(0x1B) < 0) FinishIncoming();
                    else UpdateIncoming();
                }
                if (wp == FeedbackTimer)
                {
                    Win32.KillTimer(_window.Handle, FeedbackTimer);
                    _feedback = null;
                    if (!_hidden && Form != IslandForm.Sliver) Draw();
                    else if (!_hidden && !_interaction.Dwelling) Glow(false);
                }
                if (wp == InteractionTimer) Observe();
                return 0;
            case ZoneChanged:
                if (Incoming) UpdateIncoming();
                else Observe(wp != 0);
                return 0;
            case 0x200:
            case 0x2A3:
                var hover = message == 0x200 ? Hit(lp) : Button.None;
                if (_pressed == Button.Item && _downItem is { } source && message == 0x200 &&
                    (Math.Abs((short)lp - _downX) >= Px(5) || Math.Abs((short)(lp >> 16) - _downY) >= Px(5)))
                {
                    _pressed = Button.None;
                    if (Win32.GetCapture() == _window.Handle) Win32.ReleaseCapture();
                    _downItem = null;
                    Transfer(source, true);
                    return 0;
                }
                int row = message == 0x200 ? RowAt(lp) : -1;
                if (_hover != hover || _hoverRow != row)
                {
                    _hover = hover;
                    _hoverRow = row;
                    if (Form == IslandForm.Panel) DrawPanel();
                    else if (ShowHideArrow) Draw();
                }
                return 0;
            case 0x201:
            case 0x203:
                var hit = Hit(lp);
                if (hit == Button.None) return 0;
                Win32.SetCapture(_window.Handle);
                _pressed = hit;
                _downItem = ItemAt(lp);
                _downX = (short)lp;
                _downY = (short)(lp >> 16);
                return 0;
            case 0x215:
                _pressed = Button.None;
                return 0;
            case 0x202:
                var button = _pressed;
                _pressed = Button.None;
                if (Win32.GetCapture() == _window.Handle) Win32.ReleaseCapture();
                if (button == Button.None || button != Hit(lp))
                {
                    _downItem = null;
                    return 0;
                }
                if (button is Button.Clear or Button.Item or Button.CopyPath or Button.Remove) Activate(button, lp);
                else if (button == Button.Collapse)
                {
                    _interaction.Collapse();
                    Transition();
                }
                else if (button == Button.HideShelf)
                {
                    _interaction.HideShelf();
                    Transition();
                }
                else if (button == Button.Pill)
                {
                    _interaction.Open();
                    Transition();
                }
                else
                {
                    if (button == Button.Reset) _timer.Reset();
                    else _timer.Toggle(Environment.TickCount64);
                    _seconds = _timer.Remaining(Environment.TickCount64);
                    _interaction.Activity = _timer.HasActivity;
                    Draw();
                }
                _downItem = null;
                return 0;
        }
        return null;
    }
}
