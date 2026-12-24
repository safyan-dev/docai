using DocAI.Documents;

namespace DocAI.UnitTests;

public sealed class DocumentIngestStateMachineTests
{
    static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-24T12:00:00Z");
    static readonly DateTimeOffset T1 = T0.AddMinutes(1);

    [Fact]
    public void Create_starts_queued()
    {
        var record = DocumentIngestStateMachine.Create("doc-1", T0);

        Assert.Equal("doc-1", record.DocumentId);
        Assert.Equal(IngestStatus.Queued, record.Status);
        Assert.Null(record.ErrorMessage);
        Assert.Equal(T0, record.StatusUpdatedAtUtc);
    }

    [Fact]
    public void Queued_to_processing_updates_timestamp()
    {
        var record = DocumentIngestStateMachine.Create("doc-1", T0);
        var processing = DocumentIngestStateMachine.StartProcessing(record, T1);

        Assert.Equal(IngestStatus.Processing, processing.Status);
        Assert.Equal(T1, processing.StatusUpdatedAtUtc);
    }

    [Fact]
    public void Processing_to_ready_clears_error()
    {
        var record = DocumentIngestStateMachine.Create("doc-1", T0);
        var processing = DocumentIngestStateMachine.StartProcessing(record, T1);
        var ready = DocumentIngestStateMachine.CompleteReady(processing, T1.AddMinutes(1));

        Assert.Equal(IngestStatus.Ready, ready.Status);
        Assert.Null(ready.ErrorMessage);
    }

    [Fact]
    public void Processing_to_failed_sets_error_message()
    {
        var record = DocumentIngestStateMachine.StartProcessing(
            DocumentIngestStateMachine.Create("doc-1", T0), T1);

        var failed = DocumentIngestStateMachine.Fail(record, "Could not read text", T1.AddMinutes(2));

        Assert.Equal(IngestStatus.Failed, failed.Status);
        Assert.Equal("Could not read text", failed.ErrorMessage);
    }

    [Fact]
    public void Queued_to_failed_without_processing()
    {
        var record = DocumentIngestStateMachine.Create("doc-1", T0);
        var failed = DocumentIngestStateMachine.Fail(record, "Rejected", T1);

        Assert.Equal(IngestStatus.Failed, failed.Status);
        Assert.Equal("Rejected", failed.ErrorMessage);
    }

    [Fact]
    public void Ready_is_terminal()
    {
        var ready = DocumentIngestStateMachine.CompleteReady(
            DocumentIngestStateMachine.StartProcessing(DocumentIngestStateMachine.Create("d", T0), T1), T1);

        Assert.Throws<DocumentIngestTransitionException>(() =>
            DocumentIngestStateMachine.StartProcessing(ready, T1));
    }

    [Fact]
    public void Failed_is_terminal()
    {
        var failed = DocumentIngestStateMachine.Fail(DocumentIngestStateMachine.Create("d", T0), "nope", T1);

        Assert.Throws<DocumentIngestTransitionException>(() =>
            DocumentIngestStateMachine.CompleteReady(failed, T1));
    }

    [Fact]
    public void Queued_cannot_skip_to_ready()
    {
        var queued = DocumentIngestStateMachine.Create("d", T0);
        Assert.Throws<DocumentIngestTransitionException>(() =>
            DocumentIngestStateMachine.CompleteReady(queued, T1));
    }

    [Fact]
    public void Fail_requires_non_blank_error()
    {
        var queued = DocumentIngestStateMachine.Create("d", T0);
        Assert.Throws<ArgumentException>(() => DocumentIngestStateMachine.Fail(queued, "   ", T1));
    }

    [Fact]
    public void Processing_cannot_revert_to_queued()
    {
        var processing = DocumentIngestStateMachine.StartProcessing(
            DocumentIngestStateMachine.Create("d", T0), T1);

        Assert.Throws<DocumentIngestTransitionException>(() =>
            DocumentIngestStateMachine.EnsureTransition(processing.Status, IngestStatus.Queued));
    }
}