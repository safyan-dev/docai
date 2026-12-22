using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using RagLab.Configuration;

namespace RagLab.Llm;

public sealed class OpenAiCompatibleChatClient(HttpClient http, IOptions<LlmOptions> options)
    : OpenAiCompatibleClient(http, options), IChatClient
{
    public Task<ChatCompletion> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        CancellationToken cancellationToken = default)
        => CompleteAsync(messages, null, jsonMode: false, cancellationToken);

    public async Task<ChatCompletion> CompleteAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        bool jsonMode,
        CancellationToken cancellationToken = default)
    {
        using var response = await PostAsync(
            "chat/completions",
            new
            {
                model = Options.ChatModel,
                messages,
                temperature = Options.Temperature,
                tools,
                response_format = jsonMode ? (object?)new { type = "json_object" } : null,
            },
            HttpCompletionOption.ResponseContentRead,
            cancellationToken);

        using var document = ParseResponseJson(
            await response.Content.ReadAsStringAsync(cancellationToken),
            "The chat completion endpoint returned invalid JSON");

        var message = document.RootElement
            .GetProperty("choices")[0]
            .GetProperty("message");

        var content = message.TryGetProperty("content", out var contentElement)
            && contentElement.ValueKind == JsonValueKind.String
            ? contentElement.GetString() ?? ""
            : "";

        IReadOnlyList<ChatToolCall>? toolCalls = null;
        if (message.TryGetProperty("tool_calls", out var toolCallsElement)
            && toolCallsElement.ValueKind == JsonValueKind.Array
            && toolCallsElement.GetArrayLength() > 0)
            toolCalls = toolCallsElement.EnumerateArray().Select(ParseToolCall).ToArray();

        return new ChatCompletion(content, toolCalls);
    }

    public IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        CancellationToken cancellationToken = default)
        => StreamAsync(messages, null, cancellationToken);

    public async IAsyncEnumerable<ChatStreamChunk> StreamAsync(
        IReadOnlyList<ChatMessage> messages,
        IReadOnlyList<ChatTool>? tools,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var response = await PostAsync(
            "chat/completions",
            new
            {
                model = Options.ChatModel,
                messages,
                temperature = Options.Temperature,
                tools,
                stream = true,
                stream_options = new { include_usage = true }
            },
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);

        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(cancellationToken));
        var toolCalls = new SortedDictionary<int, ToolCallAccumulator>();
        ChatUsage? usage = null;
        string? line;
        while ((line = await reader.ReadLineAsync(cancellationToken)) != null)
        {
            if (!line.StartsWith("data: ")) continue;

            var data = line[6..];
            if (data == "[DONE]") break;

            string? token = null;
            using (var document = ParseResponseJson(data, "The chat completion stream returned invalid JSON"))
            {
                var root = document.RootElement;

                if (root.TryGetProperty("choices", out var choices)
                    && choices.ValueKind == JsonValueKind.Array
                    && choices.GetArrayLength() > 0
                    && choices[0].TryGetProperty("delta", out var delta))
                {
                    if (delta.TryGetProperty("content", out var content)
                        && content.GetString() is { Length: > 0 } text)
                        token = text;

                    if (delta.TryGetProperty("tool_calls", out var toolDeltas)
                        && toolDeltas.ValueKind == JsonValueKind.Array)
                        foreach (var toolDelta in toolDeltas.EnumerateArray())
                            AccumulateToolCallDelta(toolCalls, toolDelta);
                }

                if (root.TryGetProperty("usage", out var usageElement) && usageElement.ValueKind == JsonValueKind.Object)
                {
                    usage = new ChatUsage(
                        usageElement.TryGetProperty("prompt_tokens", out var promptTokens) ? promptTokens.GetInt32() : 0,
                        usageElement.TryGetProperty("completion_tokens", out var completionTokens) ? completionTokens.GetInt32() : 0,
                        usageElement.TryGetProperty("total_tokens", out var totalTokens) ? totalTokens.GetInt32() : 0);
                }
            }

            if (token is not null)
                yield return new ChatStreamChunk(token, null, null);
        }

        // Final chunk contract: accumulated tool calls (and usage when present) surface together
        // once, at the end of the stream.
        if (toolCalls.Count > 0 || usage is not null)
            yield return new ChatStreamChunk(
                null,
                usage,
                toolCalls.Count > 0
                    ? toolCalls.Values.Select(entry => new ChatToolCall(
                        entry.Id ?? "",
                        "function",
                        new ChatFunctionCall(entry.Name ?? "", entry.Arguments.ToString()))).ToArray()
                    : null);
    }

    private static JsonDocument ParseResponseJson(string raw, string errorPrefix)
    {
        try
        {
            return JsonDocument.Parse(raw);
        }
        catch (JsonException exception)
        {
            throw new HttpRequestException($"{errorPrefix}: {exception.Message}", exception);
        }
    }

    private static ChatToolCall ParseToolCall(JsonElement element)
    {
        var function = element.TryGetProperty("function", out var functionElement)
            ? new ChatFunctionCall(
                functionElement.TryGetProperty("name", out var name) ? name.GetString() ?? "" : "",
                functionElement.TryGetProperty("arguments", out var arguments)
                    ? arguments.ValueKind == JsonValueKind.String ? arguments.GetString() ?? "" : arguments.GetRawText()
                    : "")
            : null;

        return new ChatToolCall(
            element.TryGetProperty("id", out var id) ? id.GetString() ?? "" : "",
            element.TryGetProperty("type", out var type) ? type.GetString() ?? "function" : "function",
            function);
    }

    private static void AccumulateToolCallDelta(
        SortedDictionary<int, ToolCallAccumulator> toolCalls,
        JsonElement toolDelta)
    {
        var index = toolDelta.TryGetProperty("index", out var indexElement) ? indexElement.GetInt32() : toolCalls.Count;
        if (!toolCalls.TryGetValue(index, out var entry))
        {
            entry = new ToolCallAccumulator();
            toolCalls[index] = entry;
        }

        if (toolDelta.TryGetProperty("id", out var id) && id.GetString() is { Length: > 0 } idValue)
            entry.Id = idValue;
        if (toolDelta.TryGetProperty("type", out var type) && type.GetString() is { Length: > 0 } typeValue)
            entry.Type = typeValue;

        if (toolDelta.TryGetProperty("function", out var function))
        {
            if (function.TryGetProperty("name", out var name) && name.GetString() is { Length: > 0 } nameValue)
                entry.Name = nameValue;
            if (function.TryGetProperty("arguments", out var arguments) && arguments.GetString() is { Length: > 0 } argumentsValue)
                entry.Arguments.Append(argumentsValue);
        }
    }

    private sealed class ToolCallAccumulator
    {
        public string? Id;
        public string Type = "function";
        public string? Name;
        public readonly StringBuilder Arguments = new();
    }
}
