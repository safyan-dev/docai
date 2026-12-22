using System.Text.Json;
using RagLab.Llm;
using RagLab.Search;

namespace RagLab.Tools;

/// <summary>Read-only semantic search over indexed document chunks.</summary>
public sealed class SearchDocsTool(IEmbeddingClient embeddings, IVectorSearch search) : ITool
{
    public string Name => "search_docs";

    public string Description =>
        "Search indexed document chunks by semantic similarity. " +
        "Returns the top-k matching chunks, optionally scoped to specific document ids.";

    public JsonElement Parameters => JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new
        {
            query = new { type = "string", description = "The search query." },
            k = new { type = "integer", description = "Maximum number of chunks to return.", @default = 4 },
            documentIds = new
            {
                type = "array",
                items = new { type = "string" },
                description = "Optional scope: only consider chunks belonging to these document ids.",
            },
        },
        required = new[] { "query" },
    });

    public async Task<ToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var args = invocation.Arguments;
        if (ToolArgs.GetString(args, "query", out var query) != ArgLookup.Ok)
            return ToolResult.Fail(ToolErrorCodes.InvalidArguments, "Missing or invalid required argument 'query' (string).");

        int k;
        var kLookup = ToolArgs.GetInt(args, "k", out var requestedK);
        if (kLookup == ArgLookup.Invalid)
            return ToolResult.Fail(ToolErrorCodes.InvalidArguments, "Argument 'k' must be an integer.");
        k = kLookup == ArgLookup.Missing ? 4 : requestedK;

        var documentIdsLookup = ToolArgs.GetStringArray(args, "documentIds", out var documentIds);
        if (documentIdsLookup == ArgLookup.Invalid)
            return ToolResult.Fail(ToolErrorCodes.InvalidArguments, "Argument 'documentIds' must be an array of strings.");

        var scope = documentIdsLookup == ArgLookup.Ok
            ? documentIds
            : invocation.DocumentScope;

        var queryVector = (await embeddings.EmbedAsync([query!], cancellationToken))[0];
        var hits = search.Search(queryVector, k, scope);

        var content = hits.Count == 0
            ? "No matching chunks."
            : string.Join("\n\n", hits.Select((hit, i) => $"[{i + 1}] ({hit.Chunk.DocName}) {hit.Chunk.Text}"));

        return ToolResult.Ok(content);
    }
}
