using DocAI.Search;

namespace DocAI.Rag;

public sealed record RetrievalResult(string Context, IReadOnlyList<RetrievedChunk> Sources);
