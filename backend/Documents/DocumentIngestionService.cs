using RagLab.Guardrails;
using RagLab.Llm;
using RagLab.Search;

namespace RagLab.Documents;

public sealed class DocumentIngestionService(
    IEmbeddingClient embeddings,
    ITextChunker chunker,
    IVectorStore store) : IDocumentIngestionService
{
    const int EmbeddingBatchSize = 20;

    readonly InjectionScanner injectionScanner = new();

    public async Task<IngestionResult> IngestAsync(IFormFile file)
    {
        var extension = Path.GetExtension(file.FileName);
        if (!string.Equals(extension, ".txt", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(extension, ".md", StringComparison.OrdinalIgnoreCase))
            return new IngestionResult("Only .txt and .md files are supported");

        if (file.Length == 0)
            return new IngestionResult("File is empty");

        string text;
        using (var reader = new StreamReader(file.OpenReadStream()))
            text = await reader.ReadToEndAsync();

        var texts = chunker.Split(text);
        if (texts.Count == 0)
            return new IngestionResult("File is empty");

        var vectors = new List<float[]>(texts.Count);
        foreach (var batch in texts.Chunk(EmbeddingBatchSize))
            vectors.AddRange(await embeddings.EmbedAsync(batch));

        var newId = Guid.NewGuid().ToString("N")[..8];
        var id = store.Add(texts.Select((text, i) => new Chunk(newId, file.FileName, i, text, vectors[i])));

        var findings = injectionScanner.Scan(text);
        return new IngestionResult(null, id, file.FileName, texts.Count) { InjectionFindings = findings };
    }
}
