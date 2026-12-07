using System.Text.Json;
using System.Text.Json.Serialization;
using DeskContainer.Core;
using DeskContainer.Windows;

namespace DeskContainer.App;

internal sealed record GroupClipRecord(WindowVisibilityState Window, string? Before, string After);

[JsonSerializable(typeof(GroupClipRecord))]
internal partial class GroupClipJsonContext : JsonSerializerContext;

/// <summary>Applies group-only drawing to the native icon list. Only the recovery process writes its region.</summary>
internal sealed class DesktopGroupClip(int sessionId)
{
    private readonly string _recordPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer",
        $"desktop-group-clip-{sessionId}.json");
    private string? _applied;

    public bool Run(DesktopShellSession session, DesktopIconViewState view, LayoutStore store,
        WaitHandle ownerExit, EventWaitHandle restore, EventWaitHandle ready)
    {
        var signals = new WaitHandle[] { restore, ownerExit };
        bool first = true;
        do
        {
            if (session.ReadIconViewState() is not { } current ||
                current.ViewWindow != view.ViewWindow || current.IconWindow != view.IconWindow ||
                current.ExplorerProcessId != view.ExplorerProcessId || current.ExplorerStartTimeUtc != view.ExplorerStartTimeUtc)
                return !first;

            var layout = store.Load();
            if (store.ReadOnly || store.Notice is not null) return false;
            var grouped = GetDesktopReferences(layout);
            Win32.Rect[] holes = [];
            if (current.IconWindowVisible && grouped.Count != 0)
            {
                var icons = session.ReadIconBounds(current);
                if (icons is not null)
                {
                    holes = icons.Where(icon => icon.ParsingName is { } name && grouped.Contains(name) &&
                        !icons.Any(other => other != icon && (other.ParsingName is null || !grouped.Contains(other.ParsingName)) &&
                            Overlaps(icon.Bounds, other.Bounds)))
                        .Select(icon => icon.Bounds).ToArray();
                }
            }

            if (restore.WaitOne(0) || ownerExit.WaitOne(0)) return !first;
            if (session.ReadIconViewState() != current || !Update(current, holes)) return false;
            if (first)
            {
                ready.Set();
                first = false;
            }
        }
        while (WaitHandle.WaitAny(signals, TimeSpan.FromMilliseconds(600)) == WaitHandle.WaitTimeout);
        return !first;
    }

    private static HashSet<string> GetDesktopReferences(DesktopLayout layout)
    {
        var identities = layout.DesktopIcons.Where(icon => icon.Identity is not null)
            .ToDictionary(icon => icon.ParsingName, icon => icon.Identity!.Value, StringComparer.OrdinalIgnoreCase);
        return layout.Groups.SelectMany(group => group.Members.Where(name => !group.IsMovedItem(name)))
            .Where(name => !identities.TryGetValue(name, out var stored) ||
                DesktopStorage.TryReadFileId(name, out uint volume, out ulong index) && stored == new DesktopIconIdentity(volume, index))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private static bool Overlaps(Win32.Rect one, Win32.Rect two) => one.Left < two.Right && two.Left < one.Right &&
        one.Top < two.Bottom && two.Top < one.Bottom;

    private bool Update(DesktopIconViewState view, Win32.Rect[] holes)
    {
        nint window = view.IconWindow;
        if (WindowVisibilityState.Read(window) is not { } state || state.ProcessId != view.ExplorerProcessId ||
            state.ProcessStartTimeUtc != view.ExplorerStartTimeUtc || state.SessionId != view.SessionId ||
            WindowDrawingRegion.ReadSignature(window) != _applied)
            return false;

        using var next = WindowDrawingRegion.Create(window, holes);
        if (next is null)
        {
            if (_applied is null) return true;
            if (!Restore(view)) return false;
            _applied = null;
            return true;
        }
        string signature = next.Signature();
        if (signature == _applied) return true;

        WriteRecord(new(state, _applied, signature));
        if (WindowVisibilityState.Read(window) != state || WindowDrawingRegion.ReadSignature(window) != _applied ||
            !next.Apply(window) || WindowDrawingRegion.ReadSignature(window) != signature)
            return false;
        _applied = signature;
        return true;
    }

    public bool Restore(DesktopIconViewState? view)
    {
        GroupClipRecord record;
        try
        {
            using var stream = File.OpenRead(_recordPath);
            record = JsonSerializer.Deserialize(stream, GroupClipJsonContext.Default.GroupClipRecord)
                ?? throw new InvalidDataException("组内绘制恢复记录为空。");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }

        if (view is not { } actual || WindowVisibilityState.Read(actual.IconWindow) is not { } state) return false;
        if (state with { Visible = record.Window.Visible } == record.Window)
        {
            string? signature = WindowDrawingRegion.ReadSignature(actual.IconWindow);
            if (signature is not null && (signature == record.Before || signature == record.After))
            {
                if (WindowVisibilityState.Read(actual.IconWindow) != state ||
                    WindowDrawingRegion.ReadSignature(actual.IconWindow) != signature ||
                    Win32.SetWindowRgn(actual.IconWindow, 0, 1) == 0 ||
                    WindowDrawingRegion.ReadSignature(actual.IconWindow) is not null)
                    return false;
            }
        }
        File.Delete(_recordPath);
        return true;
    }

    private void WriteRecord(GroupClipRecord record)
    {
        string temporary = _recordPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, record, GroupClipJsonContext.Default.GroupClipRecord);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, _recordPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
