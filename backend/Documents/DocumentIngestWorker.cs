using DocAI.Guardrails;
using DocAI.Llm;

namespace DocAI.Documents;

public sealed class DocumentIngestWorker(IEmbeddingClient embeddings, ITextChunker chunker) : IIngestWorker
{
    const int EmbeddingBatchSize = 20;
    readonly InjectionScanner injectionScanner = new();

    public async Task<IngestWorkerResult> ProcessAsync(
        string sessionId,
        string documentId,
        IngestFile file,
        CancellationToken cancellationToken)
    {
        var extension = Path.GetExtension(file.FileName);
        if (!string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase))
            return new IngestWorkerResult("Only .txt and .md files are supported", null);

        if (string.IsNullOrWhiteSpace(file.Text))
            return new IngestWorkerResult("File is empty", null);

        var texts = chunker.Split(file.Text);
        if (texts.Count == 0)
            return new IngestWorkerResult("File is empty", null);

        var vectors = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(EmbeddingBatchSize))
            vectors.AddRange(await embeddings.EmbedAsync(batch, cancellationToken).ConfigureAwait(false));

        var chunks = texts.Select((text, index) => new Chunk(documentId, file.FileName, index, text, vectors[index])).ToList();
        _ = injectionScanner.Scan(file.Text);
        return new IngestWorkerResult(null, chunks);
    }
}