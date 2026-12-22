using System.Text.Json;
using RagLab.Search;

namespace RagLab.Tools;

/// <summary>Read-only access to a single stored document chunk by index.</summary>
public sealed class ReadDocChunkTool(IDocumentRepository documents) : ITool
{
    public string Name => "read_doc_chunk";

    public string Description =>
        "Read the text of one chunk of an indexed document by document id and chunk index.";

    public JsonElement Parameters => JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new
        {
            documentId = new { type = "string", description = "Id of the document to read from." },
            chunkIndex = new { type = "integer", description = "Zero-based index of the chunk to read." },
        },
        required = new[] { "documentId", "chunkIndex" },
    });

    public Task<ToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var args = invocation.Arguments;
        if (ToolArgs.GetString(args, "documentId", out var documentId) != ArgLookup.Ok)
            return Task.FromResult(ToolResult.Fail(
                ToolErrorCodes.InvalidArguments, "Missing or invalid required argument 'documentId' (string)."));

        if (ToolArgs.GetInt(args, "chunkIndex", out var chunkIndex) != ArgLookup.Ok)
            return Task.FromResult(ToolResult.Fail(
                ToolErrorCodes.InvalidArguments, "Missing or invalid required argument 'chunkIndex' (integer)."));

        var document = documents.GetChunks(documentId!);
        if (document is null)
            return Task.FromResult(ToolResult.Fail(
                ToolErrorCodes.NotFound, $"Document '{documentId}' was not found."));

        var chunk = document.Chunks.FirstOrDefault(info => info.Index == chunkIndex);
        if (chunk is null)
            return Task.FromResult(ToolResult.Fail(
                ToolErrorCodes.NotFound,
                $"Chunk index {chunkIndex} is out of range for document '{documentId}' (0..{document.TotalChunks - 1})."));

        return Task.FromResult(ToolResult.Ok(chunk.Text));
    }
}
