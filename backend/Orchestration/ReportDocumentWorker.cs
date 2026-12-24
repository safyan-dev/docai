using DocAI.Llm;
using DocAI.Search;

namespace DocAI.Orchestration;

public sealed class ReportDocumentWorker(IEmbeddingClient embeddings, IVectorStore store, int maxConcurrency = 3)
    : IReportWorkerStage
{
    public async Task<IReadOnlyList<ReportDocumentFinding>> CollectDocumentFindingsAsync(
        string sessionId,
        IReadOnlyList<string> documentIds,
        string prompt,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(documentIds);
        if (documentIds.Count == 0) return [];

        using var gate = new SemaphoreSlim(maxConcurrency, maxConcurrency);
        var tasks = documentIds.Select(documentId => RunOneAsync(documentId, prompt, gate, cancellationToken));
        var rows = await Task.WhenAll(tasks).ConfigureAwait(false);
        return rows.Where(finding => finding is not null).Cast<ReportDocumentFinding>().ToList();
    }

    async Task<ReportDocumentFinding?> RunOneAsync(
        string documentId,
        string prompt,
        SemaphoreSlim gate,
        CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var queryVector = (await embeddings.EmbedAsync([prompt], cancellationToken).ConfigureAwait(false))[0];
            var hit = store.Search(queryVector, k: 1, documentIds: [documentId]).FirstOrDefault();
            if (hit is null) return null;

            return new ReportDocumentFinding(
                hit.Chunk.DocId,
                hit.Chunk.DocName,
                hit.Chunk.ChunkIndex,
                hit.Chunk.Text);
        }
        finally
        {
            gate.Release();
        }
    }
}