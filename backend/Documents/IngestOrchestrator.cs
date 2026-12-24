using DocAI.Search;

namespace DocAI.Documents;

public sealed class IngestOrchestrator(
    ISessionDocumentIngestStore store,
    IIngestWorker worker,
    int maxConcurrency = 3)
{
    public async Task<IReadOnlyList<IngestionResult>> IngestBatchAsync(
        string sessionId,
        IReadOnlyList<IngestFile> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0) return [];

        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = files.Select(file => RunOneAsync(sessionId, file, gate, cancellationToken));
        return await Task.WhenAll(tasks);
    }

    async Task<IngestionResult> RunOneAsync(
        string sessionId,
        IngestFile file,
        SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        string documentId;
        try
        {
            documentId = store.BeginIngest(sessionId, file.FileName);
        }
        catch (SessionDocumentCapExceededException exception)
        {
            return new IngestionResult(exception.Message, "", file.FileName);
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            store.MarkProcessing(documentId);
            var outcome = await worker.ProcessAsync(sessionId, documentId, file, cancellationToken).ConfigureAwait(false);
            if (outcome.Error is not null)
            {
                store.FailIngest(documentId, outcome.Error);
                return new IngestionResult(outcome.Error, documentId, file.FileName);
            }

            if (outcome.Chunks is null or { Count: 0 })
            {
                const string message = "File is empty";
                store.FailIngest(documentId, message);
                return new IngestionResult(message, documentId, file.FileName);
            }

            store.CompleteIngest(documentId, outcome.Chunks);
            return new IngestionResult(null, documentId, file.FileName, outcome.Chunks.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            store.FailIngest(documentId, "Ingest canceled");
            throw;
        }
        catch (Exception exception)
        {
            store.FailIngest(documentId, exception.Message);
            return new IngestionResult(exception.Message, documentId, file.FileName);
        }
        finally
        {
            gate.Release();
        }
    }
}