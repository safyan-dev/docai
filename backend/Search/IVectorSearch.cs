namespace RagLab.Search;

/// <summary>Vector similarity search. When <paramref name="documentIds"/> is provided, only chunks belonging to those documents are considered.</summary>
public interface IVectorSearch
{
    IReadOnlyList<RetrievedChunk> Search(float[] query, int k = 4, IReadOnlyCollection<string>? documentIds = null);
}
