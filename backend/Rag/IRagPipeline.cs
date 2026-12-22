namespace RagLab.Rag;

public interface IRagPipeline
{
    IAsyncEnumerable<RagEvent> RunAsync(
        string sessionId,
        string question,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? documentIds = null);
}
