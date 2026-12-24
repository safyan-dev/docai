using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using DocAI.Contracts;

namespace DocAI.IntegrationTests;

[Collection("Integration")]
public sealed class SessionDeliverableTests(DocAIApp app) : IAsyncLifetime
{
    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Report_persists_deliverable_retrievable_by_report_id_and_session()
    {
        app.Chat.Inner = new FakeChatClient
        {
            Reply = "# Report\n\n\"alpha finding text\" [1]\n\n## References\n[1] alpha.txt",
        };

        const string sessionId = "deliverable-session";
        const string messageId = "msg-report-1";
        await UploadAsync(sessionId, "alpha.txt", "alpha finding text");

        var reportResponse = await app.Client.PostAsJsonAsync(
            $"/api/sessions/{sessionId}/report",
            new { message = "Write a report comparing uploads", messageId });
        reportResponse.EnsureSuccessStatusCode();

        var body = await reportResponse.Content.ReadAsStringAsync();
        var done = ParseEvents(body).Last(row => row.GetProperty("type").GetString() == "done");
        var reportId = done.GetProperty("reportId").GetString();
        Assert.False(string.IsNullOrEmpty(reportId));

        var byReport = await app.Client.GetFromJsonAsync<DeliverableDto>(
            $"/api/sessions/{sessionId}/reports/{reportId}/deliverable");
        Assert.NotNull(byReport);
        Assert.Equal(reportId, byReport.ReportId);
        Assert.Contains("Report", byReport.Markdown);

        var latest = await app.Client.GetFromJsonAsync<DeliverableDto>(
            $"/api/sessions/{sessionId}/deliverables/latest?messageId={messageId}");
        Assert.NotNull(latest);
        Assert.Equal(reportId, latest.ReportId);
    }

    sealed record DeliverableDto(string ReportId, string SessionId, string? MessageId, string Markdown, string Format, string Title);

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