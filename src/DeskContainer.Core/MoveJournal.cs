using System.Text.Json.Serialization;

namespace DeskContainer.Core;

[JsonConverter(typeof(JsonStringEnumConverter<MoveOperationKind>))]
public enum MoveOperationKind
{
    MoveIntoGroup,
    RestoreToDesktop,
    TransferBetweenGroups,
}

[JsonConverter(typeof(JsonStringEnumConverter<MoveOperationState>))]
public enum MoveOperationState
{
    Pending,
    FileMoved,
    CopyVerified,
    SourceRecycled,
    LayoutCommitted,
    NeedsAttention,
}

public sealed class MoveJournalEntry
{
    public Guid OperationId { get; set; } = Guid.NewGuid();
    public Guid BatchId { get; set; }
    public MoveOperationKind Kind { get; set; }
    public MoveOperationState State { get; set; }
    public Guid GroupId { get; set; }
    public Guid? TargetGroupId { get; set; }
    public string SourcePath { get; set; } = "";
    public string TargetPath { get; set; } = "";
    public string OriginalPath { get; set; } = "";
    public bool IsDirectory { get; set; }
    public string? StagingPath { get; set; }
    public bool UsesCopyAndRecycle { get; set; } = true;
    public FileIdentity Identity { get; set; } = new();
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public string? Issue { get; set; }
}

public sealed class LastMoveInBatch
{
    public Guid BatchId { get; set; }
    public Guid GroupId { get; set; }
    public List<string> CurrentPaths { get; set; } = [];
    public DateTimeOffset MovedAtUtc { get; set; }
}

public sealed class MoveJournal
{
    public int SchemaVersion { get; set; } = 1;
    public List<MoveJournalEntry> Entries { get; set; } = [];
    public LastMoveInBatch? LastMoveIn { get; set; }
}
