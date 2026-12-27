using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App.Components;

internal sealed class IslandComponent(Func<MouseClickSubscription?> input, Action<Action> subscribe,
    Action<Action> unsubscribe) : IDesktopComponent
{
    public string Name => "灵动岛";
    public IDisposable Start() => new IslandWindow(input(), subscribe, unsubscribe);
}

internal sealed partial class IslandWindow : IDisposable
{
    private const int CompactWidth = 276, CompactHeight = 40;
    private const int PanelWidth = 384, PanelHeight = 248;
    private const uint SceneTimer = 1, InteractionTimer = 2, ZoneChanged = 0x8041;
    private readonly DesktopSurfaceWindow _window;
    private readonly IslandTimer _timer = new();
    private readonly IslandInteraction _interaction = new();
    private readonly MouseClickSubscription? _input;
    private readonly Action<Action> _unsubscribe;
    private DesktopMonitor _monitor;
    private bool _disposed, _hidden = true, _checking;
    private int _width, _height, _x, _y;
    private Button _pressed, _hover;
    private int _seconds = IslandTimer.Duration;
    private IslandForm Form => Incoming ? IslandForm.Pill : _interaction.Form;
    private enum Button { None, Pill, HideShelf, Play, Reset, Clear, Collapse, Item, CopyPath, Remove }

    public IslandWindow(MouseClickSubscription? input, Action<Action> subscribe, Action<Action> unsubscribe)
    {
        _input = input;
        _unsubscribe = unsubscribe;
        _monitor = DesktopCoordinates.GetMonitors().First(m => m.Primary);
        const uint topmost = 0x8, toolWindow = 0x80, noActivate = 0x08000000;
        _window = new DesktopSurfaceWindow("DeskContainer Island", topmost | toolWindow | noActivate,
            new(_monitor.WorkArea.Left, _monitor.WorkArea.Top, 1, 1), 0, Procedure, AppLog.WindowProcedureFailed);
        try
        {
            InitializeVisuals();
            InitializeShelf();
            RefreshScene();
            subscribe(RefreshScene);
            if (Win32.SetTimer(_window.Handle, SceneTimer, 500, 0) == 0)
                throw new InvalidOperationException("无法启动灵动岛场景检测。");
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private int Px(double dip) => (int)Math.Round(dip * _monitor.Dpi / 96);

    private void RefreshScene() => CheckScene(false);

    private void CheckScene(bool force)
    {
        if (_disposed || _checking) return;
        _checking = true;
        try
        {
            if (DesktopCoordinates.ForegroundScene(Incoming) is not { } scene) return;
            if (scene.Hidden)
            {
                if (_hidden) return;
                _hidden = true;
                EndIncoming();
                CancelInput();
                _interaction.Close();
                HideMaterial();
                StopMotion();
                Win32.ShowWindow(_window.Handle, 0);
                return;
            }
            bool place = force || _hidden || !scene.Bounds.Equals(_monitor.Bounds);
            if (place)
            {
                _monitor = DesktopCoordinates.GetMonitorAtPoint(new(scene.Bounds.Left, scene.Bounds.Top)) ?? _monitor;
                _light = DesktopAppearance.IsSystemLight();
            }
            var before = Form;
            bool running = _timer.Running;
            int seconds = _timer.Remaining(Environment.TickCount64);
            bool expired = running && seconds == 0;
            bool changed = seconds != _seconds;
            _seconds = seconds;
            _interaction.Activity = _timer.HasActivity;
            _interaction.UpdateMaximized(scene.Maximized);
            if (place)
            {
                _interaction.Close();
                CancelInput();
                _hidden = false;
                Place();
            }
            else
            {
                NativeWindow.EnsureVisibleTopmost(_window.Handle);
                if (expired) _interaction.Complete(Environment.TickCount64);
                if (before != Form) Transition();
                else if (changed && Form != IslandForm.Sliver) Draw();
                Observe();
            }
            _ = UpdateContrastAsync();
        }
        finally { _checking = false; }
    }

    private void Place()
    {
        var area = _monitor.Bounds;
        _width = Px(PanelWidth);
        _height = Px(PanelHeight + 8);
        _x = area.Left + (area.Width - _width) / 2;
        _y = area.Top;
        _window.EnsureCompositionSize(_width, _height);
        ArrangeVisuals();
        Draw();
        SetRegion();
        ShowMaterial();
        Watch();
        Position();
        PositionDropStrip();
        // A cross-monitor WM_DPICHANGED can rescale the first SetWindowPos synchronously.
        if (Win32.GetWindowRect(_window.Handle, out var actual) != 0 &&
            (actual.Width != _width || actual.Height != _height || actual.Left != _x || actual.Top != _y))
            Position();

        void Position()
        {
            if (Win32.SetWindowPos(_window.Handle, -1, _x, _y, _width, _height, 0x50) == 0)
                throw new InvalidOperationException("无法定位灵动岛。");
        }
    }

    private void CancelInput()
    {
        if (Win32.GetCapture() == _window.Handle) Win32.ReleaseCapture();
        _pressed = _hover = Button.None;
        _downItem = null;
        _input?.WatchZone(0, 0, default, false);
        Win32.KillTimer(_window.Handle, InteractionTimer);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _unsubscribe(RefreshScene);
        CancelInput();
        Win32.KillTimer(_window.Handle, SceneTimer);
        _backdrop?.Dispose();
        DisposeShelf();
        try { DisposeVisuals(); }
        finally { _window.Dispose(); }
    }
}
