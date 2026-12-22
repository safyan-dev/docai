namespace RagLab.Search;

/// <summary>Combined store contract: document CRUD plus vector search.</summary>
public interface IVectorStore : IDocumentRepository, IVectorSearch;
