using System.Numerics;
using DeskContainer.Windows;
using Microsoft.UI.Composition;

namespace DeskContainer.App.Components;

internal sealed partial class IslandWindow
{
    private readonly CompositionCanvas _compact = new(), _panel = new();
    private CompositionRoundedRectangleGeometry _geometry = null!;
    private CompositionGeometricClip _clip = null!;
    private CompositionColorBrush _background = null!, _border = null!;
    private CompositionSpriteShape _shape = null!;
    private ShapeVisual _shell = null!;
    private CompositionScopedBatch? _batch;
    private int _motionVersion;
    private int FloatingTop => Px(8);
    private int Inset => (_width - Px(CompactWidth)) / 2;

    private void InitializeVisuals()
    {
        var root = _window.Surface;
        var compositor = root.Compositor;
        _geometry = compositor.CreateRoundedRectangleGeometry();
        _clip = compositor.CreateGeometricClip(_geometry);
        _background = compositor.CreateColorBrush();
        _border = compositor.CreateColorBrush();
        _shape = compositor.CreateSpriteShape(_geometry);
        _shape.FillBrush = _background;
        _shape.StrokeBrush = _border;
        _shape.StrokeThickness = 1;
        _shell = compositor.CreateShapeVisual();
        _shell.Shapes.Add(_shape);
        root.Children.InsertAtTop(_shell);
        _compact.Attach(root);
        _compact.Visual.Clip = _clip;
        _panel.Attach(root);
        _panel.Visual.Clip = _clip;
    }

    private Win32.Rect Shell => Form switch
    {
        IslandForm.Sliver => new((_width - Px(104)) / 2, 0, Px(104), 3),
        IslandForm.Pill when _dropExpanded => DropBounds,
        IslandForm.Pill => new(Inset, FloatingTop, Px(CompactWidth), Px(CompactHeight)),
        _ => new(0, FloatingTop, _width, Px(PanelBottom) - FloatingTop)
    };
    private Vector2 ShellSize => new(Shell.Width - 1, Shell.Height - 1);
    private Vector2 ShellOffset => new(Shell.Left + .5f, Shell.Top + .5f);
    private Vector2 ShellRadius => new(Form == IslandForm.Sliver ? 1 : Px(8));
    private uint DefaultFill => _light ? 0xFCF7F7F7u : 0xFC262626u;
    private global::Windows.UI.Color Background => CompositionInk.ColorOf(Form == IslandForm.Sliver
        ? (DarkInk ? 0x80181818u : 0x80F8F8F8u) : DefaultFill);

    private global::Windows.UI.Color Border => CompositionInk.ColorOf(Form == IslandForm.Sliver
        ? (DarkInk ? 0x58181818u : 0x58F8F8F8u) : _light ? 0x15000000u : 0x16FFFFFFu);

    private void ArrangeVisuals()
    {
        HideMaterial();
        StopMotion();
        _background.Color = Background;
        _border.Color = Border;
        _shell.Size = new(_width, _height);
        _geometry.Size = ShellSize;
        _geometry.Offset = ShellOffset;
        _geometry.CornerRadius = ShellRadius;
        _compact.Visual.Offset = Vector3.Zero;
        _compact.Visual.Opacity = Form == IslandForm.Pill && !_dropExpanded ? 1 : 0;
        _panel.Visual.Opacity = Form == IslandForm.Panel || _dropExpanded ? 1 : 0;
    }

    private void SetRegion()
    {
        var r = Shell;
        nint region = Form == IslandForm.Sliver
            ? Win32.CreateRectRgn(r.Left, r.Top, r.Right, r.Bottom)
            : Win32.CreateRoundRectRgn(r.Left, r.Top, r.Right + 1, r.Bottom + 1, Px(16), Px(16));
        if (region == 0) throw new InvalidOperationException("无法创建桌面胶囊区域。");
        if (Win32.SetWindowRgn(_window.Handle, region, 1) != 0) return;
        Win32.DeleteObject(region);
        throw new InvalidOperationException("无法更新桌面胶囊区域。");
    }

    private void Glow(bool active) => AnimateColors(active, active ? IslandInteraction.Dwell : 120);

    private void AnimateColors(bool active, int milliseconds)
    {
        var accent = CompositionInk.ColorOf(Accent);
        Animate(_background, active ? accent : Background);
        Animate(_border, active ? accent : Border);

        void Animate(CompositionColorBrush brush, global::Windows.UI.Color target)
        {
            using var color = _window.Surface.Compositor.CreateColorKeyFrameAnimation();
            color.Duration = TimeSpan.FromMilliseconds(milliseconds);
            color.InsertKeyFrame(1, target);
            brush.StartAnimation(nameof(brush.Color), color);
        }
    }

    private void Transition(bool keepDropRegion = false)
    {
        if (_hidden || _disposed) return;
        NativeWindow.EnsureVisibleTopmost(_window.Handle);
        _motionVersion++;
        if (_backdrop?.Attached == true)
        {
            RestoreFill();
            _ = StartAfterFillAsync(_motionVersion, keepDropRegion);
        }
        else StartMotion(keepDropRegion);
    }

    private async Task StartAfterFillAsync(int version, bool keepDropRegion)
    {
        // Removing the backdrop before the fill is visible exposes the desktop for a frame.
        try { await _window.WhenRendered(); }
        catch (Exception error) { AppLog.WindowProcedureFailed(error); }
        if (_disposed || _hidden || version != _motionVersion) return;
        try
        {
            _backdrop?.Hide();
            StartMotion(keepDropRegion);
        }
        catch (Exception error) { AppLog.WindowProcedureFailed(error); }
    }

    private void StartMotion(bool keepDropRegion)
    {
        // Keep the larger region during contraction so the outgoing shape is not clipped.
        if (!Incoming) Win32.SetWindowRgn(_window.Handle, 0, 1);
        else if (!keepDropRegion) SetRegion();
        _hover = Button.None;
        _hoverRow = -1;
        if (Form == IslandForm.Panel)
        {
            _panelBottom = PanelBottom;
            _ = CheckFilesAsync();
        }
        else _offset = 0;
        if (Form != IslandForm.Sliver) Draw();
        Glow(false);
        ReleaseBatch();
        var compositor = _window.Surface.Compositor;
        using var ease = compositor.CreateCubicBezierEasingFunction(new(.1f, .9f), new(.2f, 1));
        _batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        _batch.Completed += Completed;
        try
        {
            // An implicit starting keyframe picks up the current presentation value on reversal.
            Move(nameof(_geometry.Size), ShellSize);
            Move(nameof(_geometry.Offset), ShellOffset);
            Move(nameof(_geometry.CornerRadius), ShellRadius);
            Fade(_compact.Visual, Form == IslandForm.Pill && !_dropExpanded);
            Fade(_panel.Visual, Form == IslandForm.Panel || _dropExpanded);
        }
        finally { _batch.End(); }
        Watch();

        void Move(string property, Vector2 target)
        {
            using var animation = compositor.CreateVector2KeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(250);
            animation.InsertKeyFrame(1, target, ease);
            _geometry.StartAnimation(property, animation);
        }

        void Fade(Visual visual, bool show)
        {
            using var animation = compositor.CreateScalarKeyFrameAnimation();
            animation.Duration = TimeSpan.FromMilliseconds(show ? 220 : 90);
            animation.InsertKeyFrame(1, show ? 1 : 0);
            visual.StartAnimation(nameof(Visual.Opacity), animation);
        }
    }

    private void Completed(object sender, CompositionBatchCompletedEventArgs args)
    {
        if (_disposed || !Equals(sender, _batch)) return;
        ReleaseBatch();
        try
        {
            SetRegion();
            ShowMaterial();
            _ = UpdateContrastAsync();
        }
        catch (Exception error) { AppLog.WindowProcedureFailed(error); }
    }

    private void StopMotion()
    {
        _motionVersion++;
        ReleaseBatch();
        _geometry.StopAnimation(nameof(_geometry.Size));
        _geometry.StopAnimation(nameof(_geometry.Offset));
        _geometry.StopAnimation(nameof(_geometry.CornerRadius));
        _background.StopAnimation(nameof(_background.Color));
        _border.StopAnimation(nameof(_border.Color));
        _compact.Visual.StopAnimation(nameof(Visual.Opacity));
        _panel.Visual.StopAnimation(nameof(Visual.Opacity));
    }

    private void ReleaseBatch()
    {
        if (_batch is null) return;
        _batch.Completed -= Completed;
        _batch.Dispose();
        _batch = null;
    }

    private void DisposeVisuals()
    {
        ReleaseBatch();
        _compact.Dispose();
        _panel.Dispose();
        _shell?.Dispose();
        _shape?.Dispose();
        _clip?.Dispose();
        _geometry?.Dispose();
        _background?.Dispose();
        _border?.Dispose();
    }
}
