using System.Text.Json;
using RagLab.Llm;
using RagLab.Search;

namespace RagLab.Tools;

/// <summary>Read-only summarization of raw text or stored document chunks via the chat client.</summary>
public sealed class SummarizeTool(IChatClient chat, IDocumentRepository documents) : ITool
{
    public string Name => "summarize";

    public string Description =>
        "Summarize text concisely. Either pass raw 'text', or a 'documentId' with an optional " +
        "'fromChunk'/'toChunk' range of chunk indexes to summarize.";

    public JsonElement Parameters => JsonSerializer.SerializeToElement(new
    {
        type = "object",
        properties = new
        {
            text = new { type = "string", description = "Raw text to summarize." },
            documentId = new { type = "string", description = "Id of a stored document to summarize." },
            fromChunk = new { type = "integer", description = "Optional first chunk index (inclusive)." },
            toChunk = new { type = "integer", description = "Optional last chunk index (inclusive)." },
        },
    });

    public async Task<ToolResult> ExecuteAsync(ToolInvocation invocation, CancellationToken cancellationToken = default)
    {
        var args = invocation.Arguments;
        var textLookup = ToolArgs.GetString(args, "text", out var text);
        var documentIdLookup = ToolArgs.GetString(args, "documentId", out var documentId);
        if (textLookup == ArgLookup.Invalid || documentIdLookup == ArgLookup.Invalid)
            return ToolResult.Fail(ToolErrorCodes.InvalidArguments, "Arguments 'text' and 'documentId' must be strings.");

        string input;
        if (textLookup == ArgLookup.Ok)
        {
            input = text!;
        }
        else if (documentIdLookup == ArgLookup.Ok)
        {
            var rangeResult = ResolveChunkRange(args, documentId!, out var input_);
            if (rangeResult is not null)
                return rangeResult;
            input = input_;
        }
        else
        {
            return ToolResult.Fail(
                ToolErrorCodes.InvalidArguments, "Provide either 'text' or 'documentId' to summarize.");
        }

        var instruction =
            "Summarize the following text concisely, preserving the key facts.\n\n" + input;
        var completion = await chat.CompleteAsync([new ChatMessage("user", instruction)], cancellationToken);

        return ToolResult.Ok(completion.Content);
    }

    ToolResult? ResolveChunkRange(JsonElement args, string documentId, out string input)
    {
        input = string.Empty;

        var document = documents.GetChunks(documentId);
        if (document is null)
            return ToolResult.Fail(ToolErrorCodes.NotFound, $"Document '{documentId}' was not found.");

        var fromLookup = ToolArgs.GetInt(args, "fromChunk", out var from);
        var toLookup = ToolArgs.GetInt(args, "toChunk", out var to);
        if (fromLookup == ArgLookup.Invalid || toLookup == ArgLookup.Invalid)
            return ToolResult.Fail(ToolErrorCodes.InvalidArguments, "Arguments 'fromChunk' and 'toChunk' must be integers.");

        var first = fromLookup == ArgLookup.Ok ? from : 0;
        var last = toLookup == ArgLookup.Ok ? to : document.TotalChunks - 1;
        if (first < 0 || last >= document.TotalChunks || first > last)
            return ToolResult.Fail(
                ToolErrorCodes.NotFound,
                $"Chunk range [{first}..{last}] is out of range for document '{documentId}' (0..{document.TotalChunks - 1}).");

        input = string.Join(
            "\n\n",
            document.Chunks.Where(info => info.Index >= first && info.Index <= last).Select(info => info.Text));
        return null;
    }
}
