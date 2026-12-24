using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DocAI.Rag;

namespace DocAI.IntegrationTests;

[Collection("Integration")]
public sealed class QuickAskChatEndpointTests(DocAIApp app) : IAsyncLifetime
{
    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Chat_quick_ask_streams_trace_with_doc_id_and_chunk_index()
    {
        app.Chat.Inner = new DocAI.Contracts.FakeChatClient { Reply = "answer " };
        const string sessionId = "quick-ask-session";
        await UploadAsync(sessionId, "facts.txt", "alpha fact for retrieval");

        var response = await app.Client.PostAsJsonAsync("/api/chat", new
        {
            sessionId,
            message = "What alpha fact is in the document?",
        });
        response.EnsureSuccessStatusCode();

        var events = ParseEvents(await response.Content.ReadAsStringAsync());
        var trace = Assert.IsType<TraceEvent>(events[0]);
        var source = Assert.Single(trace.Sources);
        Assert.False(string.IsNullOrEmpty(source.DocId));
        Assert.Equal(0, source.ChunkIndex);
        Assert.Contains("alpha", source.Excerpt, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(events, e => e is TokenEvent);
        Assert.IsType<DoneEvent>(events[^1]);
    }

    [Fact]
    public async Task Chat_report_phrase_returns_409_without_streaming_quick_ask()
    {
        var response = await app.Client.PostAsJsonAsync("/api/chat", new
        {
            sessionId = "report-blocked",
            message = "Compare all documents and write a report",
        });

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("report", json.GetProperty("intent").GetString());
    }

    async Task UploadAsync(string sessionId, string fileName, string content)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(content, Encoding.UTF8, "text/plain"), "file", fileName);
        form.Add(new StringContent(sessionId), "sessionId");
        var upload = await app.Client.PostAsync("/api/docs", form);
        upload.EnsureSuccessStatusCode();
    }

    static List<RagEvent> ParseEvents(string sse)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var events = new List<RagEvent>();
        foreach (var line in sse.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
            var json = line["data: ".Length..];
            using var doc = JsonDocument.Parse(json);
            var type = doc.RootElement.GetProperty("type").GetString();
            events.Add(type switch
            {
                "trace" => doc.RootElement.Deserialize<TraceEvent>(options)!,
                "token" => doc.RootElement.Deserialize<TokenEvent>(options)!,
                "done" => doc.RootElement.Deserialize<DoneEvent>(options)!,
                "error" => doc.RootElement.Deserialize<ErrorEvent>(options)!,
                _ => throw new InvalidOperationException($"unknown event {type}")
            });
        }
        return events;
    }
}