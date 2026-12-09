using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskContainer.Windows;

internal sealed record GroupClipRecord(WindowVisibilityState Window, string? Before, string After, byte[]? OriginalRegion = null);

[JsonSerializable(typeof(GroupClipRecord))]
internal partial class GroupClipJsonContext : JsonSerializerContext;

/// <summary>Applies an icon window region and records enough state to restore it.</summary>
public sealed class DesktopIconClip(string recordPath)
{
    private string? _applied;
    private byte[]? _original;

    public DesktopIconClip(int sessionId) : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer",
        $"desktop-group-clip-{sessionId}.json")) { }

    public bool Update(DesktopIconViewState view, IReadOnlyList<Win32.Rect> holes)
    {
        nint window = view.IconWindow;
        if (WindowVisibilityState.Read(window) is not { } state || state.ProcessId != view.ExplorerProcessId ||
            state.ProcessStartTimeUtc != view.ExplorerStartTimeUtc || state.SessionId != view.SessionId)
            return false;

        byte[]? current = WindowDrawingRegion.ReadData(window);
        string? currentSignature = WindowDrawingRegion.SignatureOf(current);
        if (_applied is not null && currentSignature != _applied)
        {
            // Another program replaced our region. Treat its new region as the baseline.
            File.Delete(recordPath);
            _applied = null;
            _original = null;
        }
        byte[]? original = _applied is not null ? _original : current;
        using var next = WindowDrawingRegion.Create(window, holes, original);
        string? signature = next?.Signature();
        if (signature is null || signature == WindowDrawingRegion.SignatureOf(original))
        {
            if (_applied is null) return true;
            if (!Restore(view)) return false;
            _applied = null;
            _original = null;
            return true;
        }
        if (signature == currentSignature) return true;

        WriteRecord(new(state, currentSignature, signature, original));
        if (WindowVisibilityState.Read(window) != state || WindowDrawingRegion.ReadSignature(window) != currentSignature ||
            !next!.Apply(window))
            return false;
        _applied = signature;
        _original = original;
        return WindowDrawingRegion.ReadSignature(window) == signature;
    }

    public bool Restore(DesktopIconViewState? view)
    {
        GroupClipRecord record;
        try
        {
            using var stream = File.OpenRead(recordPath);
            record = JsonSerializer.Deserialize(stream, GroupClipJsonContext.Default.GroupClipRecord)
                ?? throw new InvalidDataException("组内绘制恢复记录为空。");
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return true; }

        if (view is not { } actual || WindowVisibilityState.Read(actual.IconWindow) is not { } state) return false;
        if (state with { Visible = record.Window.Visible } == record.Window)
        {
            nint window = actual.IconWindow;
            string? signature = WindowDrawingRegion.ReadSignature(window);
            string? originalSignature = WindowDrawingRegion.SignatureOf(record.OriginalRegion);
            if (signature is not null && signature != originalSignature && (signature == record.Before || signature == record.After))
            {
                using var original = record.OriginalRegion is { } data ? WindowDrawingRegion.FromData(data) : null;
                if (WindowVisibilityState.Read(window) != state ||
                    WindowDrawingRegion.ReadSignature(window) != signature ||
                    (original is null ? Win32.SetWindowRgn(window, 0, 1) == 0 : !original.Apply(window)) ||
                    WindowDrawingRegion.ReadSignature(window) != originalSignature)
                    return false;
            }
        }
        File.Delete(recordPath);
        return true;
    }

    private void WriteRecord(GroupClipRecord record)
    {
        string temporary = recordPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, record, GroupClipJsonContext.Default.GroupClipRecord);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, recordPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
