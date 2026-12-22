using System.Net.Http;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RagLab.Monitoring;

namespace RagLab.IntegrationTests;

/// <summary>
/// T-14: GET /api/runs/{runId}/events SSE endpoint. Uses the shared WebApplicationFactory
/// host and publishes into the app's EventHub singleton, then reads the SSE body frame by frame.
/// </summary>
[Collection("Integration")]
public sealed class RunEventsEndpointTests(RagLabApp app) : IAsyncLifetime
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    EventHub Hub => app.Services.GetRequiredService<EventHub>();

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    /// <summary>Reads `data: {json}` frames one at a time from a live SSE response body.</summary>
    sealed class SseReader(Stream stream) : IDisposable
    {
        readonly StreamReader reader = new(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, bufferSize: 1024, leaveOpen: true);
        public List<string> RawLines { get; } = [];

        public async Task<EventEnvelope> NextAsync(CancellationToken cancellationToken = default)
        {
            while (await reader.ReadLineAsync(cancellationToken) is { } line)
            {
                RawLines.Add(line);
                if (line.StartsWith("data: ", StringComparison.Ordinal))
                    return JsonSerializer.Deserialize<EventEnvelope>(line["data: ".Length..], Json)
                        ?? throw new InvalidOperationException("SSE frame did not deserialize to an EventEnvelope");
            }
            throw new EndOfStreamException("SSE stream ended before the expected frame");
        }

        public void Dispose() => reader.Dispose();
    }

    [Fact]
    public async Task Get_events_streams_content_type_frames_and_snapshot_events()
    {
        await Hub.PublishAsync("run-1", "run.started", new { started = true });
        await Hub.PublishAsync("run-1", "step.started", new { step = "retrieve" });
        await Hub.PublishAsync("run-1", "run.completed", new { ok = true });

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/runs/run-1/events");
        using var response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        response.EnsureSuccessStatusCode();
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);

        using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var sse = new SseReader(stream);

        var frames = new List<EventEnvelope>
        {
            await sse.NextAsync(cts.Token),
            await sse.NextAsync(cts.Token),
            await sse.NextAsync(cts.Token),
            await sse.NextAsync(cts.Token),
        };

        Assert.Equal(["run.started", "step.started", "run.completed", "snapshot.complete"], frames.Select(f => f.Type));
        Assert.Equal([1, 2, 3, 0], frames.Select(f => f.Sequence));
        Assert.All(frames.Take(3), f => Assert.Equal("run-1", f.RunId));
        Assert.All(frames, f => Assert.NotEqual(default, f.TimestampUtc));

        // data: {json}\n\n framing: the first frame's JSON line, then a blank separator line
        Assert.StartsWith("data: {", sse.RawLines[0], StringComparison.Ordinal);
        Assert.Contains("\"type\":\"run.started\"", sse.RawLines[0], StringComparison.Ordinal);
        Assert.Equal(string.Empty, sse.RawLines[1]);
    }

    [Fact]
    public async Task Get_events_delivers_live_events_after_snapshot_marker()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/runs/run-2/events");
        using var response = await app.Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cts.Token);
        response.EnsureSuccessStatusCode();

        using var stream = await response.Content.ReadAsStreamAsync(cts.Token);
        using var sse = new SseReader(stream);

        var snapshot = await sse.NextAsync(cts.Token);
        Assert.Equal("snapshot.complete", snapshot.Type);

        await Hub.PublishAsync("run-2", "run.started", new { i = 1 });
        await Hub.PublishAsync("run-2", "step.output", new { i = 2 });
        await Hub.PublishAsync("run-2", "run.completed", new { i = 3 });

        var first = await sse.NextAsync(cts.Token);
        var second = await sse.NextAsync(cts.Token);
        var third = await sse.NextAsync(cts.Token);

        Assert.Equal(["run.started", "step.output", "run.completed"], (new[] { first, second, third }).Select(e => e.Type));
        Assert.Equal([1, 2, 3], (new[] { first, second, third }).Select(e => e.Sequence));
        Assert.All(new[] { first, second, third }, e => Assert.Equal("run-2", e.RunId));
    }
}
