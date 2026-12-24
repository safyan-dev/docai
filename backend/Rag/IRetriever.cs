namespace DocAI.Rag;

public interface IRetriever
{
    Task<RetrievalResult> RetrieveAsync(
        string sessionId,
        string question,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? documentIds = null);
}
