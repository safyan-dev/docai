# Search

Session-scoped document catalog, vector store, caps, and similarity search primitives.

**Owns:** `IVectorStore` / `EfVectorStore`, `IDocumentRepository`, session document limits and ingest status projection.

**Must not:** LLM prompts, report stages, or session message history.

**Entry points:** `IVectorSearch.Search`, `GetSessionDocuments`, `GetReadyDocumentIds` (used by Rag and report workers).