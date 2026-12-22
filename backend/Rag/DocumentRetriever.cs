using RagLab.Llm;
using RagLab.Search;

namespace RagLab.Rag;

public sealed class DocumentRetriever(IEmbeddingClient embeddings, IVectorSearch store) : IRetriever
{
    public async Task<RetrievalResult> RetrieveAsync(
        string question,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? documentIds = null)
    {
        var queryVector = (await embeddings.EmbedAsync([question], cancellationToken))[0];
        var hits = store.Search(queryVector, documentIds: documentIds);
        var context = string.Join("\n\n", hits.Select((hit, i) => $"[{i + 1}] ({hit.Chunk.DocName})\n{hit.Chunk.Text}"));

        return new RetrievalResult(context, hits);
    }
}
