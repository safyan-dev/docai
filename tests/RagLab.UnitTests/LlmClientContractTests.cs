using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using RagLab.Configuration;
using RagLab.Llm;
using Xunit;

namespace RagLab.UnitTests;

// T-09 contract for chat-client tool-calling + JSON mode (OpenAI-compatible wire protocol).
//
// Chosen contract:
//   ChatMessage  — optional ToolCalls (assistant) and ToolCallId (tool role); absent fields are
//                  omitted from JSON so plain messages keep the exact previous wire shape.
//   ChatTool     — { "type": "function", "function": { name, description, parameters } }; passed
//                  through verbatim as the request `tools` array.
//   ChatCompletion — CompleteAsync's return shape: Content + surfaced ToolCalls (null when the
//                  model did not call tools; each call round-trips id/type/function.name/arguments).
//   ChatStreamChunk — gains optional ToolCalls. Content tokens stream as they arrive; tool-call
//                  deltas are accumulated silently and the FINAL chunk emitted at stream end
//                  carries the fully accumulated tool calls (id, name, concatenated arguments)
//                  together with Usage when an include_usage chunk was present.
public sealed class LlmClientContractTests
{
    // ---------------------------------------------------------------- regression: plain CompleteAsync

    [Fact]
    public async Task CompleteAsync_PlainRequest_ReturnsContentAndSendsOpenAiShapedBody()
    {
        var response = JsonNode.Parse("""
            {"id":"chatcmpl-1","choices":[{"index":0,"message":{"role":"assistant","content":"Hello there"},"finish_reason":"stop"}]}
            """)!.AsObject();

        await using var scope = await CreateStubAsync(_ => StubResponse.Json(response));
        var messages = new ChatMessage[] { new("user", "hi") };

        var result = await scope.Client.CompleteAsync(messages, CancellationToken.None);

        Assert.Equal("Hello there", result.Content);
        Assert.Null(result.ToolCalls);

        var body = scope.Stub.Requests[0]!;
        Assert.Equal("stub-chat-model", body["model"]!.GetValue<string>());
        Assert.Equal(0.2, body["temperature"]!.GetValue<double>());
        Assert.Equal("Bearer test-fake-key", scope.Stub.AuthorizationHeader);
        var sentMessage = body["messages"]![0]!.AsObject();
        Assert.Equal("user", sentMessage["role"]!.GetValue<string>());
        Assert.Equal("hi", sentMessage["content"]!.GetValue<string>());
        Assert.Null(body["tools"]);
        Assert.Null(body["response_format"]);
        Assert.Null(body["stream"]);
        Assert.Null(body["stream_options"]);
    }

    // ---------------------------------------------------------------- request contract: tools + json mode

    [Fact]
    public async Task CompleteAsync_WithTools_SendsExactToolsArrayAndSurfacesToolCalls()
    {
        var response = JsonNode.Parse("""
            {"id":"chatcmpl-2","choices":[{"index":0,"message":{"role":"assistant","content":"","tool_calls":[{"id":"call_abc","type":"function","function":{"name":"get_weather","arguments":"{\"city\":\"Paris\"}"}}]},"finish_reason":"tool_calls"}]}
            """)!.AsObject();

        await using var scope = await CreateStubAsync(_ => StubResponse.Json(response));
        var tools = new ChatTool[] { WeatherTool() };
        var messages = new ChatMessage[] { new("user", "weather in paris?") };

        var result = await scope.Client.CompleteAsync(messages, tools, jsonMode: false, CancellationToken.None);

        var body = scope.Stub.Requests[0]!;
        var sentTools = body["tools"]!.AsArray();
        var sentTool = Assert.Single(sentTools)!.AsObject();
        Assert.Equal("function", sentTool["type"]!.GetValue<string>());
        Assert.Equal("get_weather", sentTool["function"]!["name"]!.GetValue<string>());
        Assert.Equal("Get the current weather for a city", sentTool["function"]!["description"]!.GetValue<string>());
        Assert.Equal(
            """{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""",
            sentTool["function"]!["parameters"]!.ToJsonString());

        var toolCall = Assert.Single(result.ToolCalls!);
        Assert.Equal("call_abc", toolCall.Id);
        Assert.Equal("function", toolCall.Type);
        Assert.Equal("get_weather", toolCall.Function!.Name);
        Assert.Equal("""{"city":"Paris"}""", toolCall.Function.Arguments);
    }

    [Fact]
    public async Task CompleteAsync_JsonMode_SendsResponseFormatJsonObject()
    {
        var response = JsonNode.Parse("""
            {"id":"chatcmpl-3","choices":[{"index":0,"message":{"role":"assistant","content":"{\"answer\":42}"}}]}
            """)!.AsObject();

        await using var scope = await CreateStubAsync(_ => StubResponse.Json(response));

        var result = await scope.Client.CompleteAsync(
            [new("user", "give me json")], null, jsonMode: true, CancellationToken.None);

        var body = scope.Stub.Requests[0]!;
        Assert.Equal("json_object", body["response_format"]!["type"]!.GetValue<string>());
        Assert.Equal("""{"answer":42}""", result.Content);
        Assert.Null(body["tools"]);
    }

    // ---------------------------------------------------------------- request contract: tool-role messages

    [Fact]
    public async Task CompleteAsync_ToolRoleMessages_SerializeToOpenAiWireShape()
    {
        var response = JsonNode.Parse("""
            {"id":"chatcmpl-4","choices":[{"index":0,"message":{"role":"assistant","content":"It is 20 degrees."}}]}
            """)!.AsObject();

        await using var scope = await CreateStubAsync(_ => StubResponse.Json(response));
        var messages = new ChatMessage[]
        {
            new("user", "weather?"),
            new("assistant", "", ToolCalls: [new ChatToolCall("call_1", "function", new ChatFunctionCall("get_weather", """{"city":"Paris"}"""))]),
            new("tool", """{"temp":20}""", ToolCallId: "call_1"),
        };

        await scope.Client.CompleteAsync(messages, CancellationToken.None);

        var body = scope.Stub.Requests[0]!;
        var user = body["messages"]![0]!.AsObject();
        Assert.Null(user["tool_calls"]);
        Assert.Null(user["tool_call_id"]);

        var assistant = body["messages"]![1]!.AsObject();
        Assert.Equal("assistant", assistant["role"]!.GetValue<string>());
        Assert.Equal("", assistant["content"]!.GetValue<string>());
        var sentToolCall = assistant["tool_calls"]![0]!.AsObject();
        Assert.Equal("call_1", sentToolCall["id"]!.GetValue<string>());
        Assert.Equal("function", sentToolCall["type"]!.GetValue<string>());
        Assert.Equal("get_weather", sentToolCall["function"]!["name"]!.GetValue<string>());
        Assert.Equal("""{"city":"Paris"}""", sentToolCall["function"]!["arguments"]!.GetValue<string>());

        var tool = body["messages"]![2]!.AsObject();
        Assert.Equal("tool", tool["role"]!.GetValue<string>());
        Assert.Equal("call_1", tool["tool_call_id"]!.GetValue<string>());
        Assert.Equal("""{"temp":20}""", tool["content"]!.GetValue<string>());
        Assert.Null(tool["tool_calls"]);
    }

    // ---------------------------------------------------------------- error contract: malformed JSON

    [Fact]
    public async Task CompleteAsync_MalformedJson_ThrowsTypedErrorWithMessage()
    {
        await using var scope = await CreateStubAsync(_ => StubResponse.Raw("this is { not json"));

        var exception = await Assert.ThrowsAsync<HttpRequestException>(
            () => scope.Client.CompleteAsync([new("user", "hi")], CancellationToken.None));

        Assert.Contains("invalid JSON", exception.Message);
    }

    // ---------------------------------------------------------------- regression: token + usage streaming

    [Fact]
    public async Task StreamAsync_TokensThenUsage_YieldsContentTokensThenUsageChunk()
    {
        await using var scope = await CreateStubAsync(_ => StubResponse.Sse(Sse(
            """{"choices":[{"index":0,"delta":{"role":"assistant","content":"Hello"}}]}""",
            """{"choices":[{"index":0,"delta":{"content":" world"}}]}""",
            """{"choices":[{"index":0,"delta":{}}],"usage":{"prompt_tokens":5,"completion_tokens":2,"total_tokens":7}}""")));

        var chunks = await scope.Client.StreamAsync([new("user", "hi")], CancellationToken.None).ToListAsync();

        Assert.Equal(3, chunks.Count);
        Assert.Equal("Hello", chunks[0].Content);
        Assert.Equal(" world", chunks[1].Content);
        Assert.Null(chunks[0].ToolCalls);
        Assert.Null(chunks[1].ToolCalls);
        Assert.Null(chunks[2].Content);
        Assert.Null(chunks[2].ToolCalls);
        Assert.Equal(5, chunks[2].Usage!.PromptTokens);
        Assert.Equal(2, chunks[2].Usage!.CompletionTokens);
        Assert.Equal(7, chunks[2].Usage!.TotalTokens);

        var body = scope.Stub.Requests[0]!;
        Assert.True(body["stream"]!.GetValue<bool>());
        Assert.True(body["stream_options"]!["include_usage"]!.GetValue<bool>());
    }

    // ---------------------------------------------------------------- streaming: tool-call delta accumulation

    [Fact]
    public async Task StreamAsync_WithTools_AccumulatesToolCallDeltasIntoFinalChunk()
    {
        await using var scope = await CreateStubAsync(_ => StubResponse.Sse(Sse(
            """{"choices":[{"index":0,"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"call_xyz","type":"function","function":{"name":"get_weather","arguments":""}}]}}]}""",
            """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"{\"ci"}}]}}]}""",
            """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"ty\":\"Paris\"}"}}]}}]}""",
            """{"choices":[{"index":0,"delta":{}}],"usage":{"prompt_tokens":9,"completion_tokens":4,"total_tokens":13}}""")));

        var chunks = await scope.Client
            .StreamAsync([new("user", "weather?")], [WeatherTool()], CancellationToken.None)
            .ToListAsync();

        // tool-only stream: no content chunks, single final chunk with the accumulated call + usage
        var final = Assert.Single(chunks);
        Assert.Null(final.Content);
        Assert.Equal(9, final.Usage!.PromptTokens);
        Assert.Equal(4, final.Usage!.CompletionTokens);
        Assert.Equal(13, final.Usage!.TotalTokens);

        var toolCall = Assert.Single(final.ToolCalls!);
        Assert.Equal("call_xyz", toolCall.Id);
        Assert.Equal("function", toolCall.Type);
        Assert.Equal("get_weather", toolCall.Function!.Name);
        Assert.Equal("""{"city":"Paris"}""", toolCall.Function.Arguments); // arguments concatenated across deltas

        var body = scope.Stub.Requests[0]!;
        var sentTool = Assert.Single(body["tools"]!.AsArray())!.AsObject();
        Assert.Equal("get_weather", sentTool["function"]!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task StreamAsync_ToolOnlyStreamWithoutUsageChunk_YieldsFinalToolCallChunk()
    {
        await using var scope = await CreateStubAsync(_ => StubResponse.Sse(Sse(
            """{"choices":[{"index":0,"delta":{"role":"assistant","tool_calls":[{"index":0,"id":"call_1","type":"function","function":{"name":"lookup","arguments":"{\"q\":"}}]}}]}""",
            """{"choices":[{"index":0,"delta":{"tool_calls":[{"index":0,"function":{"arguments":"\"rag\"}"}}]}}]}""")));

        var chunks = await scope.Client.StreamAsync([new("user", "q")], CancellationToken.None).ToListAsync();

        var final = Assert.Single(chunks);
        Assert.Null(final.Content);
        Assert.Null(final.Usage);
        var toolCall = Assert.Single(final.ToolCalls!);
        Assert.Equal("call_1", toolCall.Id);
        Assert.Equal("lookup", toolCall.Function!.Name);
        Assert.Equal("""{"q":"rag"}""", toolCall.Function.Arguments);
    }

    // ---------------------------------------------------------------- helpers

    private static ChatTool WeatherTool() => new(
        "function",
        new ChatToolDefinition(
            "get_weather",
            "Get the current weather for a city",
            JsonSerializer.Deserialize<JsonElement>("""{"type":"object","properties":{"city":{"type":"string"}},"required":["city"]}""")));

    private static string Sse(params string[] data) =>
        string.Concat(data.Select(line => $"data: {line}\n\n")) + "data: [DONE]\n\n";

    private static async Task<StubScope> CreateStubAsync(Func<JsonNode, StubResponse> handler)
    {
        var stub = await StubLlmServer.StartAsync();
        stub.Handler = handler;
        var options = Options.Create(new LlmOptions
        {
            BaseUrl = stub.BaseUrl,
            ApiKey = "test-fake-key",
            ChatModel = "stub-chat-model",
            Temperature = 0.2,
        });
        return new StubScope
        {
            Client = new OpenAiCompatibleChatClient(new HttpClient(), options),
            Stub = stub,
        };
    }

    private sealed class StubScope : IAsyncDisposable
    {
        public required OpenAiCompatibleChatClient Client { get; init; }
        public required StubLlmServer Stub { get; init; }

        public ValueTask DisposeAsync() => Stub.DisposeAsync();
    }
}

internal sealed record StubResponse(int StatusCode, string Body, string? ContentType)
{
    public static StubResponse Json(JsonObject body) => new(200, body.ToJsonString(), "application/json");
    public static StubResponse Sse(string sse) => new(200, sse, "text/event-stream");
    public static StubResponse Raw(string body) => new(200, body, "application/json");
}

internal sealed class StubLlmServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    public List<JsonNode> Requests { get; } = [];
    public string? AuthorizationHeader { get; private set; }
    public Func<JsonNode, StubResponse> Handler { get; set; } = _ => new StubResponse(500, "{}", "application/json");

    private StubLlmServer(WebApplication app) => _app = app;

    public string BaseUrl =>
        _app.Urls.First(url => url.StartsWith("http://127.0.0.1", StringComparison.Ordinal)) + "/v1";

    public static async Task<StubLlmServer> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, 0));
        var app = builder.Build();

        var server = new StubLlmServer(app);
        app.MapPost("/v1/chat/completions", async (HttpContext context) =>
        {
            using var reader = new StreamReader(context.Request.Body);
            var raw = await reader.ReadToEndAsync();
            server.Requests.Add(JsonNode.Parse(raw)!);
            server.AuthorizationHeader = context.Request.Headers.Authorization.ToString();
            var response = server.Handler(server.Requests[^1]);

            context.Response.StatusCode = response.StatusCode;
            context.Response.ContentType = response.ContentType ?? "application/json";
            await context.Response.WriteAsync(response.Body);
        });

        await app.StartAsync();
        return server;
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
