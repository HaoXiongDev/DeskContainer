using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using DeskContainer.App;
using DeskContainer.Core;
using DeskContainer.Windows;
using DeskContainer.Windows.Interop;
using Xunit;

namespace DeskContainer.Tests;

public sealed unsafe partial class DesktopShellDropTests
{
    [Fact]
    public void DragFadeUsesVisibleRowsAndPreservesStraightColor()
    {
        byte[] pixels = [
            0, 0, 0, 0,   0, 0, 0, 0,
            1, 2, 3, 255, 0, 0, 0, 0,
            1, 2, 3, 255, 0, 0, 0, 0,
            1, 2, 3, 255, 64, 32, 0, 128,
            0, 0, 0, 0,   0, 0, 0, 0,
            1, 2, 3, 255, 1, 2, 3, 255,
            0, 0, 0, 0,   0, 0, 0, 0];
        ShellDragImage.PreparePixels(pixels, 2);
        Assert.Equal(new byte[] { 0, 255, 198, 140, 0, 26, 0 },
            Enumerable.Range(0, 7).Select(i => pixels[i * 8 + 3]));
        Assert.Equal(new byte[] { 128, 64, 0, 70 }, pixels[28..32]);
        Assert.Equal(new byte[] { 1, 2, 3, 26 }, pixels[44..48]);
    }

    [Fact]
    public void DragArtworkKeepsRelativePositionsAcrossRowsAndColumns() => RunOnSta(() =>
    {
        using var activation = new TestActivationContext();
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        using var visual = DesktopShellItem.LoadVisual(workspace.Root);
        var font = new DesktopIconFont(96);
        DragArtwork Item(int x, int y) => new("folder", visual, new(x, y, 80, 96),
            new(x + 16, y + 2, 48, 48), font, 96, GroupItemGrid.IconLayoutStyle.Desktop, 2);
        DragArtwork[] items = [Item(-200, 20), Item(-40, 20), Item(-200, 220)];
        var bounds = DragArtwork.Bounds(items);
        Assert.Equal(240, bounds.Width);
        var pixels = CompositionInk.RenderPixels(bounds.Width, bounds.Height, ink =>
        {
            foreach (var item in items) item.Paint(ink, new(bounds.Left, bounds.Top));
        });
        ShellDragImage.PreparePixels(pixels, bounds.Width);
        byte MaxAlpha(int x, int y) => Enumerable.Range(y, 48).Max(row =>
            Enumerable.Range(x, 80).Max(col => pixels[(row * bounds.Width + col) * 4 + 3]));
        Assert.True(MaxAlpha(0, 0) > MaxAlpha(0, 200));
        Assert.True(MaxAlpha(0, 200) > 0);
        Assert.Equal(MaxAlpha(0, 0), MaxAlpha(160, 0));
        Assert.Equal(0, MaxAlpha(80, 0));
        Assert.Equal(0, MaxAlpha(160, 200));
    });

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_desktopLayers")]
    private static extern ref List<DesktopIconLayer> Layers(ApplicationHost host);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_desktopSelection")]
    private static extern ref DesktopSelection Selection(ApplicationHost host);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_monitors")]
    private static extern ref IReadOnlyList<LayoutMonitor> Monitors(ApplicationHost host);

    [Fact]
    public void InputChildPressPreservesMarqueeBeforeDrag() => RunOnSta(() =>
    {
        using var activation = new TestActivationContext();
        using var workspace = new TestWorkspace();
        using var host = new ApplicationHost(workspace.LayoutStore);
        var layer = new DesktopIconLayer(host, new("test", new(0, 0, 240, 120), 96, true));
        Monitors(host) = [layer.Monitor];
        Layers(host).Add(layer);
        nint input = Win32.FindWindowEx(layer.Handle, 0, "DeskContainer.Window", null);
        Assert.NotEqual(0, input);
        var selection = Selection(host);
        selection.SetCells([new("a", new(0, 0, 60, 80)), new("b", new(60, 0, 60, 80))]);
        selection.Marquee(new(0, 0, 120, 80), new HashSet<string>(), toggle: false);
        layer.Draw(selection.Cells, selection, null);

        // The global hook can post its notification before the layer receives WM_LBUTTONDOWN.
        const uint mouseClickMessage = 0x8005;
        Win32.SendMessage(host.Handle, mouseClickMessage, 0x0201, input);
        host.DesktopPress(layer, new(30, 24));
        Assert.Equal("a", selection.Focus);
        Assert.Equal(["a", "b"], selection.Selected);
        host.CancelDesktopGesture();
        Win32.SendMessage(host.Handle, mouseClickMessage, 0x0201, host.Handle);
        Assert.Empty(selection.Selected);
    });

    [Fact]
    public void BlankDesktopAndShellItemNegotiateTheirOwnEffects() => RunOnSta(VerifyShellDrop);

    [Fact]
    public void SynchronousDropPumpsMessagesWhileShellRunsOnAnotherSta() => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var processed = new ManualResetEventSlim();
        using var window = new NativeWindow("", 0x80000000, 0, new(0, 0, 80, 60), 0,
            (message, _, _) =>
            {
                if (message == 0x8001) processed.Set();
                return null;
            }, _ => { });
        int caller = Environment.CurrentManagedThreadId;
        var transfer = ShellTransfer.Run(() =>
        {
            Assert.NotEqual(caller, Environment.CurrentManagedThreadId);
            Assert.Equal(ApartmentState.STA, Thread.CurrentThread.GetApartmentState());
            Assert.NotEqual(0, Win32.PostMessage(window.Handle, 0x8001, 0, 0));
            return processed.Wait(TimeSpan.FromSeconds(5));
        });
        Assert.True(ShellTransfer.Wait(transfer));
    });

    [Theory]
    [InlineData(1u, 0u, false)]
    [InlineData(1u, 8u, true)]
    [InlineData(2u, 0u, false)]
    public void ItemDropPreservesTheDragButtonAndCurrentModifiers(uint button, uint modifiers, bool hoverItem) => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        string source = Path.Combine(workspace.Root, "release-test.txt");
        File.WriteAllText(source, "DeskContainer release test");
        nint data = CreateDataObject(workspace.Root, source);
        try
        {
            using var window = new NativeWindow("", 0x80000000, 0, new(0, 0, 120, 80), 0, (_, _, _) => null, _ => { });
            var target = new RecordingDropTarget();
            Win32.Point item = new(80, 10), blank = new(10, 10);
            using var drop = new DesktopDropTarget(window.Handle, (_, allowed) => allowed & 2,
                (_, _) => throw new InvalidOperationException("The drop should be delegated to the item."),
                error => throw new InvalidOperationException("Failed to delegate the test drop.", error),
                point => point.Equals(item) ? "target" : null, null, _ => target);
            uint effect = 7;
            Assert.Equal(0, drop.DragEnter(data, button, blank, ref effect));
            if (hoverItem) Assert.Equal(0, drop.DragOver(button, item, ref effect));
            Assert.Equal(0, drop.Drop(data, modifiers, item, ref effect));
            Assert.Equal(1u, effect);
            Assert.Equal(hoverItem ? button : button | modifiers, target.EnterKeys);
            Assert.Equal(button | modifiers, target.DropKeys);
        }
        finally { ComVtbl.Release(data); }
    });

    [Fact]
    public void NativeTooltipStaysNearThePointerAndInsideItsMonitor() => RunOnSta(() =>
    {
        nint previous = Win32.SetThreadDpiAwarenessContext(-4);
        try
        {
            foreach (var monitor in DesktopCoordinates.GetMonitors())
            {
                var area = monitor.WorkArea;
                using var owner = new NativeWindow("", 0x80000000, 0, area, 0, (_, _, _) => null, _ => { });
                using var tooltip = new DesktopToolTip(owner.Handle);
                var pointer = new Win32.Point(area.Right - 4, area.Bottom - 4);
                tooltip.Show("Desktop tooltip test", pointer, area, monitor.Dpi);
                Assert.NotEqual(0, tooltip.Handle);
                Assert.NotEqual(0, Win32.IsWindowVisible(tooltip.Handle));
                Assert.NotEqual(0, Win32.GetWindowRect(tooltip.Handle, out var bounds));
                Assert.InRange(bounds.Left, area.Left, pointer.X);
                Assert.InRange(bounds.Top, area.Top, pointer.Y);
                Assert.InRange(bounds.Right, pointer.X - 40, area.Right);
                Assert.InRange(bounds.Bottom, pointer.Y - 60, area.Bottom);
                tooltip.Hide();
                Assert.Equal(0, tooltip.Handle);
            }
        }
        finally { Win32.SetThreadDpiAwarenessContext(previous); }
    });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GroupApplicationCenterActivatesImmediately(bool local) => RunOnSta(() =>
    {
        SynchronizationContext.SetSynchronizationContext(new SynchronizationContext());
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        string folder = Directory.CreateDirectory(Path.Combine(workspace.Root, "project")).FullName;
        DesktopShellSession.CreateShortcut(workspace.Root, Path.Combine(Environment.SystemDirectory, "notepad.exe"));
        string shortcut = Directory.GetFiles(workspace.Root, "*.lnk").Single();
        DesktopShellSession.CreateShortcut(workspace.DataDirectory, folder);
        nint data = CreateDataObject(workspace.Root, folder);
        try
        {
            using var window = new NativeWindow("", 0x80000000, 0, new(0, 0, 120, 80), 0, (_, _, _) => null, _ => { });
            Assert.False(DesktopShellSession.IsApplication(Directory.GetFiles(workspace.DataDirectory, "*.lnk").Single(), window.Handle));
            Assert.True(DesktopShellSession.IsApplication(shortcut, window.Handle));
            string? active = null;
            int added = 0;
            using var drop = new FileDropTarget(window.Handle, () => !local, _ => { }, (Win32.Point? _) => { },
                allowed => allowed & 2, error => throw error, (_, allowed) => local ? allowed & 2 : null,
                (_, _) => { added++; return true; }, _ => false, null);
            Win32.Point center = new(50, 30), edge = new(80, 30);
            drop.ConfigureApplicationDrop(point => point.Equals(center) ? shortcut : null, name => active = name);
            ShellDropDescription.EnableDragText(data);
            uint effect = 7;
            Assert.Equal(0, drop.DragEnter(data, 1, center, ref effect));
            Assert.Equal(shortcut, active);
            Assert.Equal(0, drop.DragOver(1, edge, ref effect));
            Assert.Null(active);
            Assert.Equal(local ? 2u : 0u, effect);
            Assert.Equal(0, drop.DragOver(1, center, ref effect));
            Assert.Equal(shortcut, active);
            Assert.Equal("使用 %1 打开", ReadDescription(data));
            Assert.Equal(0, drop.DragOver(1, edge, ref effect));
            Assert.Null(active);
            Assert.Equal(local ? 2u : 0u, effect);
            effect = 7;
            Assert.Equal(0, drop.Drop(data, 0, edge, ref effect));
            Assert.Equal(local ? 1 : 0, added);

            var target = new RecordingDropTarget();
            drop.ResolveApplication = _ => target;
            effect = 7;
            Assert.Equal(0, drop.DragEnter(data, 1, center, ref effect));
            Assert.Equal(0, drop.Drop(data, 0, edge, ref effect));
            Assert.Equal(0u, effect);
            Assert.Equal(0u, target.DropKeys);
            Assert.Null(active);

            effect = 7;
            Assert.Equal(0, drop.DragEnter(data, 1, center, ref effect));
            Assert.Equal(0, drop.DragLeave());
            Assert.Null(active);
            Assert.Equal(0u, target.DropKeys);

            effect = 7;
            Assert.Equal(0, drop.DragEnter(data, 1, center, ref effect));
            Assert.Equal(shortcut, active);
            Assert.Equal(0, drop.Drop(data, 0, center, ref effect));
            Assert.Equal(1u, target.DropKeys);
            Assert.Null(active);
            Assert.Equal(local ? 1 : 0, added);
            Assert.True(Directory.Exists(folder));
        }
        finally { ComVtbl.Release(data); }
    });

    private sealed class RecordingDropTarget : IFileDropTarget
    {
        public uint EnterKeys { get; private set; }
        public uint DropKeys { get; private set; }
        public int DragEnter(nint data, uint keys, Win32.Point point, ref uint effect) { EnterKeys = keys; effect = 1; return 0; }
        public int DragOver(uint keys, Win32.Point point, ref uint effect) { effect = 1; return 0; }
        public int DragLeave() => 0;
        public int Drop(nint data, uint keys, Win32.Point point, ref uint effect) { DropKeys = keys; effect = 1; return 0; }
    }

    [Fact]
    public void RightButtonDropSourceWaitsForRightReleaseAndHandlesCancellation()
    {
        var source = new DesktopDropSource(() => false, button: 2);
        Assert.Equal(0, source.QueryContinueDrag(0, 2 | 8u));
        Assert.Equal(0x40100, source.QueryContinueDrag(0, 8));
        Assert.Equal(0x40101, source.QueryContinueDrag(1, 2));
        Assert.Equal(0x40101, source.QueryContinueDrag(0, 3));
    }

    [Theory]
    [InlineData(2u, true, true)]
    [InlineData(1u, true, true)]
    [InlineData(4u, true, true)]
    [InlineData(0u, true, false)]
    [InlineData(2u, false, false)]
    public void DropSourceUsesCleanArrowOnlyWhenLayeredAndDropIsAllowed(uint effect, bool showingLayered, bool expected)
    {
        Assert.Equal(expected, DesktopDropSource.ShouldUseCleanArrowCursor(effect, showingLayered));
        Assert.False(ShellDropDescription.IsShowingLayered(0));
    }

    [Fact]
    public void ItemHoverDelaySkipsTransientHoverAndStillDropsImmediately() => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        string source = Path.Combine(workspace.Root, "hover-test.txt");
        File.WriteAllText(source, "hover delay test");
        nint data = CreateDataObject(workspace.Root, source);
        try
        {
            using var window = new NativeWindow("", 0x80000000, 0, new(0, 0, 120, 80), 0, (_, _, _) => null, _ => { });
            var target = new RecordingDropTarget();
            int resolveCount = 0;
            Win32.Point item = new(80, 10), blank = new(10, 10);
            using var drop = new DesktopDropTarget(window.Handle, (_, allowed) => allowed & 2,
                (_, _) => true,
                error => throw new InvalidOperationException("Failed to delegate the test drop.", error),
                point => point.Equals(item) ? "target" : null, null,
                _ => { resolveCount++; return target; },
                itemResolveDelayMs: 60);

            uint effect = 7;
            Assert.Equal(0, drop.DragEnter(data, 1, blank, ref effect));
            Assert.Equal(2u, effect);
            Assert.Equal(0, resolveCount);

            effect = 7;
            Assert.Equal(0, drop.DragOver(1, item, ref effect));
            Assert.Equal(2u, effect);
            Assert.Equal(0, resolveCount);

            Thread.Sleep(80);
            effect = 7;
            Assert.Equal(0, drop.DragOver(1, item, ref effect));
            Assert.Equal(1u, effect);
            Assert.Equal(1, resolveCount);

            Assert.Equal(0, drop.DragOver(1, blank, ref effect));
            Assert.Equal(2u, effect);

            effect = 7;
            Assert.Equal(0, drop.Drop(data, 0, item, ref effect));
            Assert.Equal(1u, effect);
            Assert.Equal(2, resolveCount);
        }
        finally { ComVtbl.Release(data); }
    });

    [Fact]
    public void WarmUpDesktopFolderAndCachedDragRejectEmptyInput() => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        DesktopShellSession.WarmUpDesktopFolder();
        Assert.Null(DesktopShellSession.TryDragCachedSelection([], 0, () => false, _ => { }));
    });

    [Fact]
    public void MouseClickSubscriptionRunsHooksOffCallerThreadAndDisposesCleanly()
    {
        using var receiver = new NativeWindow("", 0x80000000, 0, new(0, 0, 80, 60), 0, (_, _, _) => null, _ => { });
        using var subscription = new MouseClickSubscription(receiver.Handle, 0x8005, 0x8008);
        subscription.WatchPointerLeave(receiver.Handle, 0x800C);
        subscription.AcknowledgePointerLeave(receiver.Handle);
        subscription.WatchEscape(0x800A);
        subscription.WatchEscape(0);
    }

    [Fact]
    public void CachedBackgroundAndEmptySelectionMenusBehaveSafely() => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var window = new NativeWindow("", 0x80000000, 0, new(0, 0, 80, 60), 0, (_, _, _) => null, _ => { });
        using var backgroundMenu = DesktopShellSession.TryCreateLocalBackgroundMenu(window.Handle);
        Assert.Null(DesktopShellSession.TryCreateCachedSelectionMenu([], window.Handle));
    });

    [Fact]
    public void LayoutMenuKeepsShellPasteAndOnlyRecognizesEnabledUndo() => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var shell = DesktopShellSession.TryCreateLocalBackgroundMenu(0);
        Assert.NotNull(shell);
        nint menu = Win32.CreatePopupMenu();
        Assert.NotEqual(0, menu);
        try
        {
            Win32.AppendMenu(menu, 0, 41, "刷新(&E)");
            Win32.AppendMenu(menu, 0x800, 0, null);
            Win32.AppendMenu(menu, 1, 42, "粘贴(&P)");
            Win32.AppendMenu(menu, 1, 43, "撤消 复制(&U)\tCtrl+Z");
            shell.RemoveLayoutCommands(menu);
            Assert.True(shell.IsPaste(menu, 42));
            Assert.Equal(0u, shell.FindUndo(menu));
            Win32.AppendMenu(menu, 0, 44, "撤消 重命名(&U)\tCtrl+Z");
            Assert.Equal(44u, shell.FindUndo(menu));
        }
        finally { Win32.DestroyMenu(menu); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClipboardPasteCopiesMovesAndCreatesShortcutsThroughTheShell(bool background) => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        using var clipboard = new DesktopShellClipboard();
        using var owner = new NativeWindow("", 0x80000000, 0, new(0, 0, 120, 80), 0, (_, _, _) => null, _ => { });
        string destination = Directory.CreateDirectory(Path.Combine(workspace.Root, "destination")).FullName;
        string source = Path.Combine(workspace.Root, "clipboard-test.txt");
        File.WriteAllText(source, "DeskContainer paste test");
        OleGetClipboard(out nint previous);
        nint data = CreateDataObject(workspace.Root, source);
        try
        {
            bool Paste(bool shortcut = false) => background
                ? ShellTransfer.Wait(clipboard.PasteFilesAsync(destination, shortcut))
                : clipboard.PasteFiles(destination, owner.Handle, shortcut);

            clipboard.Set(data, cut: false);
            Assert.Equal((true, true), DesktopShellClipboard.DesktopPasteOptions());
            Assert.True(Paste());
            string copy = Path.Combine(destination, Path.GetFileName(source));
            Assert.True(SpinWait.SpinUntil(() => File.Exists(copy), TimeSpan.FromSeconds(5)));
            Assert.True(File.Exists(source));

            string duplicate = Assert.Single(ShellTransfer.Wait(clipboard.PasteWithPathsAsync(workspace.Root)));
            Assert.NotEqual(source, duplicate);
            Assert.Equal("DeskContainer paste test", File.ReadAllText(duplicate));

            Assert.True(ShellTransfer.Wait(clipboard.PasteFilesAsync(workspace.Root)));
            Assert.True(SpinWait.SpinUntil(() => Directory.GetFiles(workspace.Root, "*.txt").Length == 3,
                TimeSpan.FromSeconds(5)));
            Assert.All(Directory.GetFiles(workspace.Root, "*.txt"),
                file => Assert.Equal("DeskContainer paste test", File.ReadAllText(file)));

            Assert.True(Paste(shortcut: true));
            Assert.True(SpinWait.SpinUntil(() => Directory.GetFiles(destination, "*.lnk").Length == 1, TimeSpan.FromSeconds(5)));
            File.Delete(copy);

            clipboard.Set(data, cut: true);
            Assert.True(Paste());
            Assert.True(SpinWait.SpinUntil(() => File.Exists(copy) && !File.Exists(source), TimeSpan.FromSeconds(5)));
        }
        finally
        {
            if (clipboard.IsCurrent) OleSetClipboard(previous);
            ComVtbl.Release(previous);
            ComVtbl.Release(data);
        }
    });

    [Fact]
    public void ShellCreatesUniqueFoldersWithoutReplacingExistingItems() => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        string parent = Directory.CreateDirectory(Path.Combine(workspace.Root, "new folders")).FullName;
        string first = Path.Combine(parent, "新建文件夹");
        Assert.True(DesktopShellSession.CreateFolder(parent, "新建文件夹", 0));
        string marker = Path.Combine(first, "existing.txt");
        File.WriteAllText(marker, "existing folder");
        Assert.True(DesktopShellSession.CreateFolder(parent, "新建文件夹", 0));
        Assert.Equal(2, Directory.GetDirectories(parent).Length);
        string? created = DesktopShellSession.CreateFolderWithPath(parent, "新建文件夹", 0);
        Assert.NotNull(created);
        Assert.NotEqual(first, created);
        Assert.True(Directory.Exists(created));
        Assert.Equal(3, Directory.GetDirectories(parent).Length);
        Assert.Equal("existing folder", File.ReadAllText(marker));
    });

    [Fact]
    public void BatchRenameKeepsFileContentsAndLetsTheShellResolveConflicts() => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        string first = Path.Combine(workspace.Root, "first.txt");
        string second = Path.Combine(workspace.Root, "second.md");
        string occupied = Path.Combine(workspace.Root, "Test (1).txt");
        File.WriteAllText(first, "first");
        File.WriteAllText(second, "second");
        File.WriteAllText(occupied, "existing");
        Assert.True(DesktopShellSession.RenameFiles([(first, "Test (1).txt"), (second, "Test (2).md")], 0));
        Assert.Equal("existing", File.ReadAllText(occupied));
        Assert.Equal("second", File.ReadAllText(Path.Combine(workspace.Root, "Test (2).md")));
        Assert.False(File.Exists(first));
        Assert.Contains(Directory.GetFiles(workspace.Root, "*.txt"), file => File.ReadAllText(file) == "first");
    });

    private static void RunOnSta(Action verify)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { verify(); }
            catch (Exception error) { failure = error; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(15)));
        Assert.Null(failure);
    }

    private static void VerifyShellDrop()
    {
        using var activation = new TestActivationContext();
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        string source = Path.Combine(workspace.Root, "drop-test.txt");
        string application = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        string destination = Directory.CreateDirectory(Path.Combine(workspace.Root, "destination")).FullName;
        DesktopShellSession.CreateShortcut(destination, application);
        string shortcut = Directory.GetFiles(destination, "*.lnk").Single();
        File.WriteAllText(source, "DeskContainer drag test");
        nint data = CreateDataObject(workspace.Root, source);
        try
        {
            using var window = new NativeWindow("", 0x80000000, 0, new(0, 0, 120, 80), 0, (_, _, _) => null, _ => { });
            Win32.Point applicationPoint = new(80, 10), blankPoint = new(10, 10), folderPoint = new(50, 10), shortcutPoint = new(100, 10);
            Win32.Point? placed = null;
            using var drop = new DesktopDropTarget(window.Handle, (candidate, allowed) =>
                DesktopDropTarget.SameData(candidate, data) ? allowed & 2 : null,
                (_, point) => { placed = point; return true; },
                error => throw new InvalidOperationException("Failed to negotiate with the Shell drop target.", error),
                point => point.Equals(applicationPoint) ? application : point.Equals(shortcutPoint) ? shortcut :
                    point.Equals(folderPoint) ? destination : null, null);
            ShellDragImage.InitializeSource(data, new(0, 0, 48, 48), new(20, 20),
                (ink, _) => ink.Fill(new(0, 0, 48, 48), 0xFF2D67CD, 6));

            uint effect = 7;
            Assert.Equal(0, drop.DragEnter(data, 1, blankPoint, ref effect));
            Assert.Equal(2u, effect);
            Assert.Equal(0, drop.DragOver(1, applicationPoint, ref effect));
            Assert.Equal(1u, effect);
            Assert.False(string.IsNullOrWhiteSpace(ReadDescription(data)));
            Assert.Equal(0, drop.DragOver(1, shortcutPoint, ref effect));
            Assert.Equal(1u, effect);
            Assert.False(string.IsNullOrWhiteSpace(ReadDescription(data)));

            bool layered = ShellDropDescription.IsShowingLayered(data);
            for (int i = 0; i < 8; i++)
            {
                Assert.Equal(0, drop.DragOver(1, i % 2 == 0 ? applicationPoint : shortcutPoint, ref effect));
                Assert.Equal(1u, effect);
                Assert.Equal(layered, ShellDropDescription.IsShowingLayered(data));
                Assert.False(string.IsNullOrWhiteSpace(ReadDescription(data)));
            }

            // The pointer can leave an icon between the final hover notification and release.
            Assert.Equal(0, drop.Drop(data, 0, blankPoint, ref effect));
            Assert.Equal(2u, effect);
            Assert.Equal(blankPoint, placed);
            Assert.True(File.Exists(source));

            effect = 7;
            Assert.Equal(0, drop.DragEnter(data, 9, folderPoint, ref effect)); // MK_CONTROL | MK_LBUTTON
            Assert.Equal(1u, effect);
            Assert.Equal(0, drop.Drop(data, 8, folderPoint, ref effect));
            Assert.Equal(1u, effect);
            string copied = Path.Combine(destination, Path.GetFileName(source));
            Assert.True(SpinWait.SpinUntil(() => File.Exists(copied), TimeSpan.FromSeconds(5)));
            Assert.Equal(File.ReadAllText(source), File.ReadAllText(copied));
        }
        finally { ComVtbl.Release(data); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void VirtualFilePasteUsesShellWithoutSourcePaths(bool intoGroup) => RunOnSta(() =>
    {
        using var ole = new OleApartment();
        using var workspace = new TestWorkspace();
        Guid iid = new("0000010E-0000-0000-C000-000000000046");
        Marshal.ThrowExceptionForHR(SHCreateDataObject(0, 0, null, 0, in iid, out nint data));
        try
        {
            const string name = "远程文件-test.txt";
            var contents = "remote content"u8;
            // FILEGROUPDESCRIPTORW with one FILEDESCRIPTORW, FD_FILESIZE.
            var descriptor = new byte[4 + 592];
            BitConverter.TryWriteBytes(descriptor.AsSpan(), 1);
            BitConverter.TryWriteBytes(descriptor.AsSpan(4), 0x40);
            BitConverter.TryWriteBytes(descriptor.AsSpan(4 + 68), contents.Length);
            System.Text.Encoding.Unicode.GetBytes(name, descriptor.AsSpan(4 + 72));
            SetFormat(data, "FileGroupDescriptorW", -1, descriptor);
            var format = new DataFormat { Id = (ushort)RegisterClipboardFormat("FileContents"), Aspect = 1, Index = 0, Type = 4 };
            fixed (byte* bytes = contents)
            {
                var medium = new DataMedium { Type = 4, Handle = SHCreateMemStream(bytes, (uint)contents.Length) };
                Assert.NotEqual(0, medium.Handle);
                var set = (delegate* unmanaged[Stdcall]<nint, DataFormat*, DataMedium*, int, int>)(*(nint**)data)[7];
                int hr = set(data, &format, &medium, 1);
                if (hr < 0) ReleaseStgMedium(ref medium);
                Marshal.ThrowExceptionForHR(hr);
            }
            Assert.Empty(FileDropTarget.ReadPaths(data));
            using var clipboard = new DesktopShellClipboard();
            Marshal.ThrowExceptionForHR(OleGetClipboard(out nint previous));
            try
            {
                Marshal.ThrowExceptionForHR(OleSetClipboard(data));
                Assert.Equal((true, false), DesktopShellClipboard.DesktopPasteOptions());
                Assert.False(DesktopShellClipboard.HasFilePaths);
                Assert.False(ShellTransfer.Wait(clipboard.PasteFilesAsync(workspace.Root, asShortcut: true)));
                string path = Path.Combine(workspace.Root, name);
                if (intoGroup)
                    Assert.Equal(path, Assert.Single(ShellTransfer.Wait(clipboard.PasteWithPathsAsync(workspace.Root))));
                else
                    Assert.True(ShellTransfer.Wait(clipboard.PasteFilesAsync(workspace.Root)));
                Assert.Equal("remote content", File.ReadAllText(path));
            }
            finally
            {
                if (OleIsCurrentClipboard(data) == 0) OleSetClipboard(previous);
                ComVtbl.Release(previous);
            }
        }
        finally { ComVtbl.Release(data); }
    });

    private static void SetFormat(nint data, string name, int index, ReadOnlySpan<byte> bytes)
    {
        var format = new DataFormat { Id = (ushort)RegisterClipboardFormat(name), Aspect = 1, Index = index, Type = 1 };
        nint memory = GlobalAlloc(2, (nuint)bytes.Length);
        try
        {
            nint pointer = GlobalLock(memory);
            Assert.NotEqual(0, pointer);
            try { bytes.CopyTo(new Span<byte>((void*)pointer, bytes.Length)); }
            finally { GlobalUnlock(memory); }
            var medium = new DataMedium { Type = 1, Handle = memory };
            var set = (delegate* unmanaged[Stdcall]<nint, DataFormat*, DataMedium*, int, int>)(*(nint**)data)[7];
            Marshal.ThrowExceptionForHR(set(data, &format, &medium, 1));
            memory = 0;
        }
        finally { if (memory != 0) GlobalFree(memory); }
    }

    [LibraryImport("ole32.dll")] private static partial int OleIsCurrentClipboard(nint data);
    [LibraryImport("shlwapi.dll")] private static partial nint SHCreateMemStream(byte* bytes, uint size);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalAlloc(uint flags, nuint bytes);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalFree(nint memory);

    private static nint CreateDataObject(string directory, string file)
    {
        Marshal.ThrowExceptionForHR(DesktopShellItem.ParseDisplayName(directory, 0, out nint folder, 0, out _));
        nint item = 0;
        try
        {
            Marshal.ThrowExceptionForHR(DesktopShellItem.ParseDisplayName(file, 0, out item, 0, out _));
            nint child = ILFindLastID(item);
            Guid iid = new("0000010E-0000-0000-C000-000000000046");
            Marshal.ThrowExceptionForHR(SHCreateDataObject(folder, 1, &child, 0, in iid, out nint data));
            return data;
        }
        finally
        {
            ShellPidl.Free(item);
            ShellPidl.Free(folder);
        }
    }

    private static string? ReadDescription(nint pointer)
    {
        var format = new DataFormat
        {
            Id = (ushort)RegisterClipboardFormat("DropDescription"), Aspect = 1, Index = -1, Type = 1,
        };
        DataMedium medium = default;
        var getData = (delegate* unmanaged[Stdcall]<nint, DataFormat*, DataMedium*, int>)(*(nint**)pointer)[3];
        if (getData(pointer, &format, &medium) != 0) return null;
        try
        {
            nint text = GlobalLock(medium.Handle);
            if (text == 0) return null;
            try { return Marshal.PtrToStringUni(text + sizeof(int)); }
            finally { GlobalUnlock(medium.Handle); }
        }
        finally { ReleaseStgMedium(ref medium); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataFormat
    {
        public ushort Id;
        public nint Target;
        public uint Aspect;
        public int Index;
        public uint Type;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataMedium
    {
        public uint Type;
        public nint Handle, Release;
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHCreateDataObject(nint folder, uint count, nint* children, nint inner, in Guid iid, out nint data);
    [LibraryImport("shell32.dll")] private static partial nint ILFindLastID(nint item);
    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string format);
    [LibraryImport("kernel32.dll")] private static partial nint GlobalLock(nint handle);
    [LibraryImport("kernel32.dll")] private static partial int GlobalUnlock(nint handle);
    [LibraryImport("ole32.dll")] private static partial void ReleaseStgMedium(ref DataMedium medium);
    [LibraryImport("ole32.dll")] private static partial int OleGetClipboard(out nint data);
    [LibraryImport("ole32.dll")] private static partial int OleSetClipboard(nint data);
}
