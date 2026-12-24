namespace DocAI.Documents;

/// <summary>In-memory ingest status holder for orchestration (not an EF entity).</summary>
public sealed record DocumentIngestRecord(
    string DocumentId,
    IngestStatus Status,
    string? ErrorMessage = null,
    DateTimeOffset? StatusUpdatedAtUtc = null);

/// <summary>Thrown when <see cref="DocumentIngestStateMachine"/> rejects a transition.</summary>
public sealed class DocumentIngestTransitionException : Exception
{
    public IngestStatus From { get; }
    public IngestStatus To { get; }

    public DocumentIngestTransitionException(IngestStatus from, IngestStatus to)
        : base($"invalid ingest transition {from} -> {to}")
    {
        From = from;
        To = to;
    }
}

/// <summary>
/// Deterministic ingest status transitions:
///   Queued -> Processing
///   Queued -> Failed
///   Processing -> Ready
///   Processing -> Failed
/// Ready and Failed are terminal.
/// </summary>
public static class DocumentIngestStateMachine
{
    public static DocumentIngestRecord Create(string documentId, DateTimeOffset atUtc) =>
        new(documentId, IngestStatus.Queued, StatusUpdatedAtUtc: atUtc);

    public static DocumentIngestRecord StartProcessing(DocumentIngestRecord record, DateTimeOffset atUtc)
    {
        EnsureTransition(record.Status, IngestStatus.Processing);
        return record with { Status = IngestStatus.Processing, StatusUpdatedAtUtc = atUtc, ErrorMessage = null };
    }

    public static DocumentIngestRecord CompleteReady(DocumentIngestRecord record, DateTimeOffset atUtc)
    {
        EnsureTransition(record.Status, IngestStatus.Ready);
        return record with { Status = IngestStatus.Ready, StatusUpdatedAtUtc = atUtc, ErrorMessage = null };
    }

    public static DocumentIngestRecord Fail(DocumentIngestRecord record, string errorMessage, DateTimeOffset atUtc)
    {
        EnsureTransition(record.Status, IngestStatus.Failed);
        ArgumentException.ThrowIfNullOrWhiteSpace(errorMessage);
        return record with { Status = IngestStatus.Failed, ErrorMessage = errorMessage, StatusUpdatedAtUtc = atUtc };
    }

    public static void EnsureTransition(IngestStatus from, IngestStatus to)
    {
        if (IsAllowed(from, to)) return;
        throw new DocumentIngestTransitionException(from, to);
    }

    static bool IsAllowed(IngestStatus from, IngestStatus to) => (from, to) switch
    {
        (IngestStatus.Queued, IngestStatus.Processing) => true,
        (IngestStatus.Queued, IngestStatus.Failed) => true,
        (IngestStatus.Processing, IngestStatus.Ready) => true,
        (IngestStatus.Processing, IngestStatus.Failed) => true,
        _ => false,
    };
}