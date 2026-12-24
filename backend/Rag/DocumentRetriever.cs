using DocAI.Llm;
using DocAI.Search;

namespace DocAI.Rag;

public sealed class DocumentRetriever(IEmbeddingClient embeddings, IVectorStore store) : IRetriever
{
    public async Task<RetrievalResult> RetrieveAsync(
        string sessionId,
        string question,
        CancellationToken cancellationToken = default,
        IReadOnlyCollection<string>? documentIds = null)
    {
        var scopedIds = documentIds is { Count: > 0 }
            ? documentIds
            : store.GetReadyDocumentIds(sessionId);

        var queryVector = (await embeddings.EmbedAsync([question], cancellationToken))[0];
        var hits = scopedIds.Count == 0
            ? []
            : store.Search(queryVector, documentIds: scopedIds);
        var context = string.Join("\n\n", hits.Select((hit, i) => $"[{i + 1}] ({hit.Chunk.DocName})\n{hit.Chunk.Text}"));

        return new RetrievalResult(context, hits);
    }
}
