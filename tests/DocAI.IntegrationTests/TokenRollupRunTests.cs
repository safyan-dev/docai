using System.Net.Http.Json;
using System.Text.Json;
using DocAI.Contracts;

namespace DocAI.IntegrationTests;

/// <summary>
/// T-23: token/duration/cost rollups surfaced on GET /api/runs/{id} and GET /api/runs.
/// Runs the standard 2-step NoOp plan (10 prompt / 5 completion tokens per step) through
/// the real worker path; durations are derived from the persisted run/execution
/// timestamps, and estimatedCostUsd comes from the configured price table.
/// </summary>
[Collection("Integration")]
public sealed class TokenRollupRunTests(DocAIApp app) : IAsyncLifetime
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

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    async Task<string> CreateApprovedPlanAsync()
    {
        app.Chat.Inner = new FakeChatClient { Reply = ValidPlanJson };
        var created = await app.Client.PostAsJsonAsync("/api/tasks", new
        {
            task = "summarize doc11",
            documentIds = new[] { "doc11" },
        });
        created.EnsureSuccessStatusCode();
        var planId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("planId").GetString()!;

        (await app.Client.PostAsJsonAsync($"/api/plans/{planId}/submit", new { })).EnsureSuccessStatusCode();
        (await app.Client.PostAsJsonAsync($"/api/plans/{planId}/approve", new { approvedBy = "tester" })).EnsureSuccessStatusCode();
        return planId;
    }

    async Task<JsonElement> RunToCompletionAsync()
    {
        var planId = await CreateApprovedPlanAsync();
        var created = await app.Client.PostAsJsonAsync($"/api/plans/{planId}/runs", new { });
        created.EnsureSuccessStatusCode();
        var runId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("runId").GetString()!;

        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            using var response = await app.Client.GetAsync($"/api/runs/{runId}");
            response.EnsureSuccessStatusCode();
            var run = await response.Content.ReadFromJsonAsync<JsonElement>();
            if (run.GetProperty("status").GetString() == "completed" &&
                run.GetProperty("promptTokens").GetInt32() == 20)
                return run;
            await Task.Delay(50);
        }
        throw new TimeoutException($"run {runId} did not complete with token rollups within 10s");
    }

    [Fact]
    public async Task CompletedRun_ExposesTokenDurationAndCostRollups()
    {
        var run = await RunToCompletionAsync();

        Assert.Equal(20, run.GetProperty("promptTokens").GetInt32());
        Assert.Equal(10, run.GetProperty("completionTokens").GetInt32());

        var runDurationMs = run.GetProperty("durationMs").GetDouble();
        Assert.True(runDurationMs > 0);
        var expectedRunDuration = (run.GetProperty("finishedAt").GetDateTimeOffset()
                                 - run.GetProperty("startedAt").GetDateTimeOffset()).TotalMilliseconds;
        Assert.InRange(runDurationMs, expectedRunDuration - 0.01, expectedRunDuration + 0.01);

        // Estimate from the configured price table: 20 in @ $0.10/1M + 10 out @ $0.40/1M.
        Assert.InRange(run.GetProperty("estimatedCostUsd").GetDouble(), 6e-6 - 1e-12, 6e-6 + 1e-12);

        var executions = run.GetProperty("executions").EnumerateArray().ToList();
        Assert.Equal(2, executions.Count);
        foreach (var execution in executions)
        {
            Assert.Equal(10, execution.GetProperty("promptTokens").GetInt32());
            Assert.Equal(5, execution.GetProperty("completionTokens").GetInt32());

            var durationMs = execution.GetProperty("durationMs").GetDouble();
            Assert.True(durationMs > 0);
            var expectedDuration = (execution.GetProperty("finishedAt").GetDateTimeOffset()
                                  - execution.GetProperty("startedAt").GetDateTimeOffset()).TotalMilliseconds;
            Assert.InRange(durationMs, expectedDuration - 0.01, expectedDuration + 0.01);
        }
    }

    [Fact]
    public async Task RunList_IncludesTokenTotalsPerRun()
    {
        var run = await RunToCompletionAsync();
        var runId = run.GetProperty("id").GetString()!;

        var list = await app.Client.GetFromJsonAsync<JsonElement>("/api/runs?status=completed");
        var match = list.EnumerateArray().Single(e => e.GetProperty("id").GetString() == runId);

        Assert.Equal(20, match.GetProperty("promptTokens").GetInt32());
        Assert.Equal(10, match.GetProperty("completionTokens").GetInt32());
        Assert.True(match.GetProperty("durationMs").GetDouble() > 0);
        Assert.InRange(match.GetProperty("estimatedCostUsd").GetDouble(), 6e-6 - 1e-12, 6e-6 + 1e-12);
    }
}
