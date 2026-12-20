namespace DeskContainer.Windows;

// UIPI hides input state from a process that does not own the foreground window: GetAsyncKeyState
// reports 0 while the user is genuinely holding a button, and a background window's capture can be
// taken away. A WH_MOUSE_LL hook still receives every physical transition, so its record of the
// button state survives an elevated foreground window such as Task Manager.
internal sealed class MouseButtonState
{
    private const uint LeftDown = 0x0201, LeftUp = 0x0202, RightDown = 0x0204, RightUp = 0x0205;
    private const uint MiddleDown = 0x0207, MiddleUp = 0x0208;
    private const int MiddleButton = 0x04; // VK_MBUTTON

    private int _tracking;
    private int _left, _right, _middle;

    /// <summary>True while an installed low-level mouse hook records the button state.</summary>
    public bool IsTracking => Volatile.Read(ref _tracking) != 0;

    /// <summary>Starts trusting <see cref="Record"/>; a button may already be held, so seed it from the system.</summary>
    public void Start()
    {
        Volatile.Write(ref _left, Held(DesktopMouse.LeftButton));
        Volatile.Write(ref _right, Held(DesktopMouse.RightButton));
        Volatile.Write(ref _middle, Held(MiddleButton));
        Volatile.Write(ref _tracking, 1);
    }

    public void Stop()
    {
        Volatile.Write(ref _tracking, 0);
        Volatile.Write(ref _left, 0);
        Volatile.Write(ref _right, 0);
        Volatile.Write(ref _middle, 0);
    }

    /// <summary>Records the button transition of a low-level mouse hook message.</summary>
    public void Record(uint message)
    {
        switch (message)
        {
            case LeftDown or LeftUp:
                Set(VirtualKeyOf(DesktopMouse.LeftButton, DesktopMouse.IsSwapped), message == LeftDown);
                break;
            case RightDown or RightUp:
                Set(VirtualKeyOf(DesktopMouse.RightButton, DesktopMouse.IsSwapped), message == RightDown);
                break;
            case MiddleDown or MiddleUp:
                Set(MiddleButton, message == MiddleDown);
                break;
        }
    }

    /// <summary>Button state recorded by the hook; false while no hook feeds it.</summary>
    public bool IsHeld(int virtualKey) => IsTracking && Read(virtualKey) != 0;

    /// <summary>
    /// Whether the button is held. GetAsyncKeyState can only fail toward "released", so it is combined
    /// with the hook record instead of replacing it.
    /// </summary>
    public bool IsPressed(int virtualKey) => Win32.GetAsyncKeyState(virtualKey) < 0 || IsHeld(virtualKey);

    // The hook reports logical buttons, while GetAsyncKeyState always reports the physical one.
    internal static int VirtualKeyOf(int logicalButton, bool swapped) =>
        swapped && logicalButton is DesktopMouse.LeftButton or DesktopMouse.RightButton ?
            DesktopMouse.LeftButton + DesktopMouse.RightButton - logicalButton : logicalButton;

    private static int Held(int virtualKey) => Win32.GetAsyncKeyState(virtualKey) < 0 ? 1 : 0;

    private int Read(int virtualKey) => virtualKey switch
    {
        DesktopMouse.LeftButton => Volatile.Read(ref _left),
        DesktopMouse.RightButton => Volatile.Read(ref _right),
        MiddleButton => Volatile.Read(ref _middle),
        _ => 0,
    };

    private void Set(int virtualKey, bool down)
    {
        if (virtualKey == DesktopMouse.LeftButton) Volatile.Write(ref _left, down ? 1 : 0);
        else if (virtualKey == DesktopMouse.RightButton) Volatile.Write(ref _right, down ? 1 : 0);
        else if (virtualKey == MiddleButton) Volatile.Write(ref _middle, down ? 1 : 0);
    }
}
