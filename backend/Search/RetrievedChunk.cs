using DocAI.Documents;

namespace DocAI.Search;

public sealed record RetrievedChunk(Chunk Chunk, float Score);
