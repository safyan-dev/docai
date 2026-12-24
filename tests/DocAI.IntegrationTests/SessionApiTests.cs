using System.Net.Http.Json;

namespace DocAI.IntegrationTests;

[Collection("Integration")]
public sealed class SessionApiTests(DocAIApp app) : IAsyncLifetime
{
    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    sealed record SessionSummary(string Id, string Summary, DateTime CreatedAt);
    sealed record SessionMessage(string Role, string Content);
    sealed record SessionDetail(
        string Id,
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

        var detail = await app.Client.GetFromJsonAsync<SessionDetail>($"/api/sessions/{created.Id}");
        Assert.NotNull(detail);
        Assert.Equal(created.Id, detail.Id);
        Assert.Contains(detail.Messages, message => message.Role == "user" && message.Content == "hello session api");
    }
}