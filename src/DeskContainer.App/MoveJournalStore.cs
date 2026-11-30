using System.Text.Json;
using System.Text.Json.Serialization;
using DeskContainer.Core;

namespace DeskContainer.App;

[JsonSerializable(typeof(MoveJournal))]
[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, PropertyNameCaseInsensitive = true)]
internal partial class MoveJournalJsonContext : JsonSerializerContext;

internal sealed class MoveJournalStore
{
    private readonly string _path;
    public bool ReadOnly { get; private set; }
    public string? Notice { get; private set; }

    public MoveJournalStore(string? directory = null)
    {
        string root = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeskContainer");
        _path = Path.Combine(root, "move-journal.json");
    }

    public string FilePath => _path;

    public MoveJournal Load()
    {
        ReadOnly = false;
        Notice = null;
        if (!File.Exists(_path) && !File.Exists(_path + ".bak")) return new();
        try { return Read(_path); }
        catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
        {
            Notice = $"操作恢复记录读取失败，已尝试备份。{exception.Message}";
            try { return Read(_path + ".bak"); }
            catch (Exception backup) when (backup is IOException or JsonException or InvalidDataException or UnauthorizedAccessException)
            {
                ReadOnly = true;
                Notice = "操作恢复记录与备份均无法加载，已暂停快捷方式移入/移回操作。";
                return new();
            }
        }
    }

    private MoveJournal Read(string path)
    {
        var journal = JsonSerializer.Deserialize(File.ReadAllText(path), MoveJournalJsonContext.Default.MoveJournal)
            ?? throw new InvalidDataException("操作恢复记录为空。");
        if (journal.SchemaVersion > 1)
        {
            ReadOnly = true;
            Notice = "操作恢复记录由更新版本创建，请升级应用。";
            return new();
        }
        if (journal.SchemaVersion != 1 || journal.Entries is null)
            throw new InvalidDataException("操作恢复记录版本或内容无效。");

        foreach (var entry in journal.Entries)
        {
            if (entry is null || string.IsNullOrWhiteSpace(entry.SourcePath) ||
                string.IsNullOrWhiteSpace(entry.TargetPath) || string.IsNullOrWhiteSpace(entry.OriginalPath) ||
                entry.Identity is null)
                throw new InvalidDataException("操作恢复记录条目无效。");
        }

        return journal;
    }

    public void Save(MoveJournal journal)
    {
        if (ReadOnly) throw new InvalidOperationException(Notice);
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        string temporary = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, journal, MoveJournalJsonContext.Default.MoveJournal);
                stream.Flush(true);
            }

            bool valid = false;
            if (File.Exists(_path))
            {
                try { Read(_path); valid = !ReadOnly; }
                catch (Exception exception) when (exception is IOException or JsonException or InvalidDataException) { }
                if (ReadOnly) throw new InvalidOperationException(Notice);
                File.Replace(temporary, _path, valid ? _path + ".bak" : null);
            }
            else
            {
                File.Move(temporary, _path);
            }
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }
}
