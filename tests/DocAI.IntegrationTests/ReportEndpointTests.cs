using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DocAI.Contracts;

namespace DocAI.IntegrationTests;

[Collection("Integration")]
public sealed class ReportEndpointTests(DocAIApp app) : IAsyncLifetime
{
    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Report_streams_stage_progress_in_order_then_done_markdown()
    {
        app.Chat.Inner = new FakeChatClient
        {
            Reply = "# Report\n\n\"alpha finding text\" [1]\n\n## References\n[1] alpha.txt",
        };

        const string sessionId = "report-sse-session";
        await UploadAsync(sessionId, "alpha.txt", "alpha finding text for the report worker");

        var response = await app.Client.PostAsJsonAsync(
            $"/api/sessions/{sessionId}/report",
            new { message = "Compare documents and write a report" });
        response.EnsureSuccessStatusCode();

        var events = ParseEvents(await response.Content.ReadAsStringAsync());
        var stages = events
            .Where(row => row.TryGetProperty("type", out var type) && type.GetString() == "stage")
            .Select(row => (Name: row.GetProperty("stage").GetString()!, Complete: row.GetProperty("complete").GetBoolean()))
            .ToList();

        Assert.Equal(
            [
                ("orchestrate", false), ("orchestrate", true),
                ("workers", false), ("workers", true),
                ("verifier", false), ("verifier", true),
                ("writer", false), ("writer", true),
            ],
            stages);

        var done = events.Last();
        Assert.Equal("done", done.GetProperty("type").GetString());
        Assert.Contains("Report", done.GetProperty("markdown").GetString());
    }

    async Task UploadAsync(string sessionId, string fileName, string content)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(content, Encoding.UTF8, "text/plain"), "files", fileName);
        await app.Client.PostAsync($"/api/sessions/{sessionId}/documents", form);
    }

    static List<JsonElement> ParseEvents(string sse)
    {
        var events = new List<JsonElement>();
        foreach (var line in sse.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!line.StartsWith("data: ", StringComparison.Ordinal)) continue;
            events.Add(JsonDocument.Parse(line["data: ".Length..]).RootElement);
        }

        return events;
    }
}