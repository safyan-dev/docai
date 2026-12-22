using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RagLab.Contracts;
using RagLab.Orchestration;

namespace RagLab.IntegrationTests;

/// <summary>
/// T-11: POST /api/tasks plans an NL task via the LLM (jsonMode) and stores the
/// validated draft through IPlanStore.
/// </summary>
[Collection("Integration")]
public sealed class PlannerEndpointTests(RagLabApp app) : IAsyncLifetime
{
    const string ValidPlanJson = """
        {
          "goal": "summarize doc doc11",
          "steps": [
            { "id": "s1", "agent": "retriever", "title": "collect context", "instruction": "retrieve chunks",
              "tools": ["search_docs"] },
            { "id": "s2", "agent": "writer", "title": "write summary", "instruction": "summarize",
              "dependsOn": ["s1"], "tools": ["summarize"] }
          ]
        }
        """;

    IPlanStore Store() => app.Services.GetRequiredService<IPlanStore>();

    public async Task InitializeAsync() => await app.ResetAsync();

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task ValidTaskAndDocuments_CreatesDraftPlan_Returns201()
    {
        app.Chat.Inner = new FakeChatClient { Reply = ValidPlanJson };

        var response = await app.Client.PostAsJsonAsync("/api/tasks", new
        {
            task = "summarize doc11",
            documentIds = new[] { "doc11" },
        });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var planId = body.GetProperty("planId").GetString();
        Assert.False(string.IsNullOrWhiteSpace(planId));

        var plan = body.GetProperty("plan");
        var steps = plan.GetProperty("steps").EnumerateArray().ToList();
        Assert.NotEmpty(steps);
        Assert.Equal("summarize doc doc11", plan.GetProperty("goal").GetString());

        var jsonMode = Assert.IsType<FakeChatClient>(app.Chat.Inner).LastJsonMode;
        Assert.True(jsonMode);

        var store = app.Services.GetRequiredService<IPlanStore>();
        var record = await store.GetAsync(planId!);
        Assert.NotNull(record);
        Assert.Equal(PlanStatus.Draft, record.Status);
        Assert.Equal("summarize doc doc11", record.Plan.Goal);
    }

    [Fact]
    public async Task MalformedLlmJson_TypedErrorAndNothingStored()
    {
        app.Chat.Inner = new FakeChatClient { Reply = "not json at all" };
        var countBefore = (await Store().ListAsync()).Count;

        var response = await app.Client.PostAsJsonAsync("/api/tasks", new
        {
            task = "summarize doc11",
            documentIds = new[] { "doc11" },
        });

        var (status, error) = await ReadErrorAsync(response);
        Assert.True(status is HttpStatusCode.BadGateway
            or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity,
            $"unexpected status {status}");
        Assert.Contains("parse", error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(countBefore, (await Store().ListAsync()).Count);
    }

    [Fact]
    public async Task ValidatorFailingLlmJson_TypedValidationErrorAndNothingStored()
    {
        const string badToolJson = """
            {
              "goal": "summarize",
              "steps": [
                { "id": "s1", "agent": "writer", "title": "work", "instruction": "do work",
                  "tools": ["web_browse"] }
              ]
            }
            """;
        app.Chat.Inner = new FakeChatClient { Reply = badToolJson };
        var countBefore = (await Store().ListAsync()).Count;

        var response = await app.Client.PostAsJsonAsync("/api/tasks", new
        {
            task = "summarize doc11",
            documentIds = new[] { "doc11" },
        });

        var (status, error) = await ReadErrorAsync(response);
        Assert.True(status is HttpStatusCode.BadGateway
            or HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity,
            $"unexpected status {status}");
        Assert.Contains("web_browse", error);
        Assert.Equal(countBefore, (await Store().ListAsync()).Count);
    }

    [Fact]
    public async Task EmptyTask_Returns400MentioningTask_NoLlmCall()
    {
        app.Chat.Inner = new FakeChatClient { Reply = ValidPlanJson };
        var countBefore = (await Store().ListAsync()).Count;

        var response = await app.Client.PostAsJsonAsync("/api/tasks", new
        {
            task = "",
            documentIds = new[] { "doc11" },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var (_, error) = await ReadErrorAsync(response);
        Assert.Contains("task", error, StringComparison.OrdinalIgnoreCase);

        var fake = Assert.IsType<FakeChatClient>(app.Chat.Inner);
        Assert.Equal(0, fake.StreamCallCount);
        Assert.Empty(fake.LastStreamRequest);

        Assert.Equal(countBefore, (await Store().ListAsync()).Count);
    }

    static async Task<(HttpStatusCode Status, string Error)> ReadErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var error = body.TryGetProperty("error", out var errorElement)
            ? errorElement.GetString() ?? ""
            : body.GetRawText();
        return (response.StatusCode, error);
    }
}
