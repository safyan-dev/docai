namespace DocAI.Documents;

public interface IIngestWorker
{
    Task<IngestWorkerResult> ProcessAsync(
        string sessionId,
        string documentId,
        IngestFile file,
        CancellationToken cancellationToken);
}