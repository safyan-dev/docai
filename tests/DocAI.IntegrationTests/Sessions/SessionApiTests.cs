using System.Net.Http.Json;

namespace DocAI.IntegrationTests;

[Collection("Integration")]
public sealed class SessionApiTests(DocAIApp app) : IAsyncLifetime
{
    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    sealed record SessionSummary(string Id, string Title, string Summary, DateTime CreatedAt);
    sealed record SessionMessage(string Role, string Content);
    sealed record SessionDetail(
        string Id,
        string Title,
        string Summary,
        DateTime CreatedAt,
        IReadOnlyList<SessionMessage> Messages,
        IReadOnlyList<string> DocumentIds);
    sealed record CreateSessionResponse(string Id);

    [Fact]
    public async Task Sessions_list_create_and_load_round_trip()
    {
        var create = await app.Client.PostAsync("/api/sessions", null);
        create.EnsureSuccessStatusCode();
        var created = await create.Content.ReadFromJsonAsync<CreateSessionResponse>();
        Assert.False(string.IsNullOrEmpty(created!.Id));

        await app.Client.PostAsJsonAsync("/api/chat", new { sessionId = created.Id, message = "hello session api" });

        var list = await app.Client.GetFromJsonAsync<List<SessionSummary>>("/api/sessions");
        Assert.Contains(list!, row => row.Id == created.Id);
        // Sidebar name: derived from the prompt, never the hash id.
        Assert.Contains(list!, row => row.Id == created.Id && row.Title == "hello session api");

        var detail = await app.Client.GetFromJsonAsync<SessionDetail>($"/api/sessions/{created.Id}");
        Assert.NotNull(detail);
        Assert.Equal(created.Id, detail.Id);
        Assert.Equal("hello session api", detail.Title);
        Assert.Contains(detail.Messages, message => message.Role == "user" && message.Content == "hello session api");
    }

    [Fact]
    public async Task Report_intent_prompt_names_the_chat_with_report_prefix()
    {
        var create = await app.Client.PostAsync("/api/sessions", null);
        var created = await create.Content.ReadFromJsonAsync<CreateSessionResponse>();

        // The UI routes report intent to the report endpoint; naming happens there
        // even when the pipeline itself has nothing to report on.
        await app.Client.PostAsJsonAsync($"/api/sessions/{created!.Id}/report", new { message = "Write a report based on the differences between the three contracts" });

        var list = await app.Client.GetFromJsonAsync<List<SessionSummary>>("/api/sessions");
        var row = Assert.Single(list!, s => s.Id == created.Id);
        Assert.StartsWith("Report —", row.Title);
        Assert.EndsWith("…", row.Title);
    }
}