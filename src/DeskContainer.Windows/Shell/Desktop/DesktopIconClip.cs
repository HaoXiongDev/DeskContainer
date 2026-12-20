using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskContainer.Windows;

internal sealed record GroupClipRecord(WindowVisibilityState Window, string? Before, string After, byte[]? OriginalRegion = null);

[JsonSerializable(typeof(GroupClipRecord))]
internal partial class GroupClipJsonContext : JsonSerializerContext;

/// <summary>Restores regions recorded by releases that supported group-only desktop mode.</summary>
public sealed class DesktopIconClip(string recordPath)
{
    public DesktopIconClip(int sessionId) : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer",
        $"desktop-group-clip-{sessionId}.json")) { }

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
        if (record.Window.IsSameWindow(state))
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

}
