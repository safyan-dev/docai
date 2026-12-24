using DocAI.Documents;

namespace DocAI.Search;

public static class DocumentRepositoryExtensions
{
    public static string Add(this IDocumentRepository repository, IEnumerable<Chunk> chunks) =>
        repository.Add(DocumentSessionKeys.UnscopedUpload, chunks);
}