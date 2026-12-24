namespace DocAI.Documents;

public sealed record IngestWorkerResult(string? Error, IReadOnlyList<Chunk>? Chunks);