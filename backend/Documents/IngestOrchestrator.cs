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

        var jobs = new List<IngestJob>(files.Count);
        foreach (var file in files)
        {
            try
            {
                var documentId = store.BeginIngest(sessionId, file.FileName);
                jobs.Add(new IngestJob(file, documentId, CapError: null));
            }
            catch (SessionDocumentCapExceededException exception)
            {
                jobs.Add(new IngestJob(file, "", exception.Message));
            }
        }

        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = jobs.Select(job => job.CapError is not null
            ? Task.FromResult(new IngestionResult(job.CapError, "", job.File.FileName))
            : ProcessAsync(sessionId, job, gate, cancellationToken));
        return await Task.WhenAll(tasks);
    }

    async Task<IngestionResult> ProcessAsync(
        string sessionId,
        IngestJob job,
        SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (job.File.Error is not null)
            {
                store.FailIngest(job.DocumentId, job.File.Error);
                return new IngestionResult(job.File.Error, job.DocumentId, job.File.FileName);
            }

            store.MarkProcessing(job.DocumentId);
            var outcome = await worker.ProcessAsync(sessionId, job.DocumentId, job.File, cancellationToken).ConfigureAwait(false);
            if (outcome.Error is not null)
            {
                store.FailIngest(job.DocumentId, outcome.Error);
                return new IngestionResult(outcome.Error, job.DocumentId, job.File.FileName);
            }

            if (outcome.Chunks is null or { Count: 0 })
            {
                const string message = "File is empty";
                store.FailIngest(job.DocumentId, message);
                return new IngestionResult(message, job.DocumentId, job.File.FileName);
            }

            store.CompleteIngest(job.DocumentId, outcome.Chunks);
            return new IngestionResult(null, job.DocumentId, job.File.FileName, outcome.Chunks.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            store.FailIngest(job.DocumentId, "Ingest canceled");
            throw;
        }
        catch (Exception exception)
        {
            store.FailIngest(job.DocumentId, exception.Message);
            return new IngestionResult(exception.Message, job.DocumentId, job.File.FileName);
        }
        finally
        {
            gate.Release();
        }
    }

    sealed record IngestJob(IngestFile File, string DocumentId, string? CapError);
}