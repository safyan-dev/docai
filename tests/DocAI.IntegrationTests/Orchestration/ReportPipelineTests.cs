using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DocAI.Contracts;

namespace DocAI.IntegrationTests;

[Collection("Integration")]
public sealed class ReportPipelineTests(DocAIApp app) : IAsyncLifetime
{
    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Report_end_to_end_includes_stages_citations_and_persisted_deliverable_without_plan_api()
    {
        app.Chat.Inner = new FakeChatClient
        {
            Reply = "# Session report\n\n\"alpha evidence\" [1]\n\n## References\n[1] alpha.txt",
        };

        const string sessionId = "e2e-report";
        await UploadAsync(sessionId, "alpha.txt", "alpha evidence for report");

        using var reportRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/sessions/{sessionId}/report")
        {
            Content = JsonContent.Create(new { message = "Compare and write a report" }),
        };
        var reportResponse = await app.Client.SendAsync(reportRequest);
        reportResponse.EnsureSuccessStatusCode();

        var sse = await reportResponse.Content.ReadAsStringAsync();
        Assert.Contains("\"type\":\"stage\"", sse, StringComparison.Ordinal);
        Assert.Contains("\"type\":\"done\"", sse, StringComparison.Ordinal);

        var done = ParseEvents(sse).Last(row => row.GetProperty("type").GetString() == "done");
        var reportId = done.GetProperty("reportId").GetString();
        Assert.Matches(@"\[\d+\]", done.GetProperty("markdown").GetString());

        var deliverable = await app.Client.GetFromJsonAsync<JsonElement>(
            $"/api/sessions/{sessionId}/reports/{reportId}/deliverable");
        Assert.Contains("[1]", deliverable.GetProperty("markdown").GetString());
    }

    async Task UploadAsync(string sessionId, string fileName, string content)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(content, Encoding.UTF8, "text/plain"), "files", fileName);
        (await app.Client.PostAsync($"/api/sessions/{sessionId}/documents", form)).EnsureSuccessStatusCode();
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