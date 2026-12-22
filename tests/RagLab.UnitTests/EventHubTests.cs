using RagLab.Monitoring;

namespace RagLab.UnitTests;

/// <summary>
/// T-14: EventHub semantics. Pure in-memory tests (no HTTP): snapshot-then-live
/// subscription, fan-out to multiple subscribers, run isolation, monotonic per-run
/// sequences, subscriber cancellation, bounded ring buffer, and run cleanup.
/// </summary>
public sealed class EventHubTests
{
    /// <summary>Subscribes and collects the buffered snapshot up to and including snapshot.complete.</summary>
    static async Task<(List<EventEnvelope> Snapshot, IAsyncEnumerator<EventEnvelope> Events)> SubscribeUntilSnapshot(
        EventHub hub, string runId, CancellationToken cancellationToken = default)
    {
        var events = hub.SubscribeAsync(runId, cancellationToken).GetAsyncEnumerator(cancellationToken);
        List<EventEnvelope> snapshot = [];
        while (await events.MoveNextAsync())
        {
            snapshot.Add(events.Current);
            if (events.Current.Type == EventHub.SnapshotComplete) break;
        }
        return (snapshot, events);
    }

    static async Task DisposeAsync(IAsyncEnumerator<EventEnvelope> events) => await events.DisposeAsync();

    [Fact]
    public async Task Publish_before_subscriber_late_subscriber_receives_full_history_then_live()
    {
        var hub = new EventHub();
        for (var i = 1; i <= 5; i++)
            await hub.PublishAsync("run-1", "step.started", new { i });

        var (snapshot, events) = await SubscribeUntilSnapshot(hub, "run-1");
        try
        {
            Assert.Equal([1, 2, 3, 4, 5], snapshot.Where(e => e.Type != EventHub.SnapshotComplete).Select(e => (int)e.Sequence));
            Assert.All(snapshot.Take(5), e => Assert.Equal("run-1", e.RunId));

            await hub.PublishAsync("run-1", "step.output", new { text = "live" });
            Assert.True(await events.MoveNextAsync());
            Assert.Equal(6, events.Current.Sequence);
            Assert.Equal("step.output", events.Current.Type);
        }
        finally
        {
            await DisposeAsync(events);
        }
    }

    [Fact]
    public async Task Publish_with_active_subscriber_all_events_delivered()
    {
        var hub = new EventHub();
        var (snapshot, events) = await SubscribeUntilSnapshot(hub, "run-1");
        try
        {
            Assert.Empty(snapshot.Where(e => e.Type != EventHub.SnapshotComplete));

            const int count = 20;
            for (var i = 1; i <= count; i++)
                await hub.PublishAsync("run-1", "step.output", new { i });

            var received = new List<EventEnvelope>();
            for (var i = 0; i < count; i++)
            {
                Assert.True(await events.MoveNextAsync());
                received.Add(events.Current);
            }

            Assert.Equal(
                Enumerable.Range(1, count),
                received.Select(e => (int)e.Sequence));
        }
        finally
        {
            await DisposeAsync(events);
        }
    }

    [Fact]
    public async Task Multiple_subscribers_on_same_run_each_receive_everything()
    {
        var hub = new EventHub();
        var (firstSnapshot, first) = await SubscribeUntilSnapshot(hub, "run-1");
        var (secondSnapshot, second) = await SubscribeUntilSnapshot(hub, "run-1");

        try
        {
            for (var i = 1; i <= 10; i++)
                await hub.PublishAsync("run-1", "run.progress", new { i });

            var firstReceived = new List<EventEnvelope>();
            var secondReceived = new List<EventEnvelope>();
            for (var i = 0; i < 10; i++)
            {
                Assert.True(await first.MoveNextAsync());
                firstReceived.Add(first.Current);
                Assert.True(await second.MoveNextAsync());
                secondReceived.Add(second.Current);
            }

            Assert.Equal(firstReceived.Select(e => e.Sequence), secondReceived.Select(e => e.Sequence));
            Assert.Equal(Enumerable.Range(1, 10), firstReceived.Select(e => (int)e.Sequence));
        }
        finally
        {
            await DisposeAsync(first);
            await DisposeAsync(second);
        }
    }

    [Fact]
    public async Task Different_run_ids_are_fully_isolated()
    {
        var hub = new EventHub();
        var (runASnapshot, runA) = await SubscribeUntilSnapshot(hub, "run-a");
        var (runBSnapshot, runB) = await SubscribeUntilSnapshot(hub, "run-b");

        try
        {
            Assert.All(runASnapshot, e => Assert.Equal("run-a", e.RunId));
            Assert.All(runBSnapshot, e => Assert.Equal("run-b", e.RunId));

            for (var i = 1; i <= 3; i++)
                await hub.PublishAsync("run-a", "step.started", new { run = "a", i });
            for (var i = 1; i <= 3; i++)
                await hub.PublishAsync("run-b", "step.started", new { run = "b", i });

            var a = new List<EventEnvelope>();
            var b = new List<EventEnvelope>();
            for (var i = 0; i < 3; i++)
            {
                Assert.True(await runA.MoveNextAsync());
                a.Add(runA.Current);
                Assert.True(await runB.MoveNextAsync());
                b.Add(runB.Current);
            }

            Assert.All(a, e => Assert.Equal("run-a", e.RunId));
            Assert.All(b, e => Assert.Equal("run-b", e.RunId));
            Assert.Equal([1, 2, 3], a.Select(e => (int)e.Sequence));
            Assert.Equal([1, 2, 3], b.Select(e => (int)e.Sequence));
        }
        finally
        {
            await DisposeAsync(runA);
            await DisposeAsync(runB);
        }
    }

    [Fact]
    public async Task Sequence_numbers_strictly_monotonic_starting_at_one_per_run()
    {
        var hub = new EventHub();
        var types = new[] { "run.started", "step.started", "step.output", "toolcall.started", "toolcall.finished", "guardrail.flagged", "approval.required", "run.progress", "run.completed", "run.failed" };
        foreach (var (type, index) in types.Select((type, index) => (type, index)))
            await hub.PublishAsync("run-1", type, new { index });

        var (firstSnapshot, _) = await SubscribeUntilSnapshot(hub, "run-1");
        Assert.Equal(Enumerable.Range(1, types.Length), firstSnapshot.Take(types.Length).Select(e => (int)e.Sequence));
        Assert.Equal(types, firstSnapshot.Take(types.Length).Select(e => e.Type));

        for (var i = 1; i <= 3; i++)
            await hub.PublishAsync("run-2", "run.progress", new { i });

        var (runTwoSnapshot, runTwoEvents) = await SubscribeUntilSnapshot(hub, "run-2");
        Assert.Equal([1, 2, 3], runTwoSnapshot.Where(e => e.Type != EventHub.SnapshotComplete).Select(e => (int)e.Sequence));
        await DisposeAsync(runTwoEvents);
    }

    [Fact]
    public async Task Subscriber_cancellation_does_not_affect_publisher_or_other_subscribers()
    {
        var hub = new EventHub();
        using var cancelledCts = new CancellationTokenSource();
        var (_, cancelled) = await SubscribeUntilSnapshot(hub, "run-1", cancelledCts.Token);
        var (survivorSnapshot, survivor) = await SubscribeUntilSnapshot(hub, "run-1");

        cancelledCts.Cancel();

        for (var i = 1; i <= 5; i++)
            await hub.PublishAsync("run-1", "run.progress", new { i });

        try
        {
            var received = new List<EventEnvelope>();
            for (var i = 0; i < 5; i++)
            {
                Assert.True(await survivor.MoveNextAsync());
                received.Add(survivor.Current);
            }
            Assert.Equal(Enumerable.Range(1, 5), received.Select(e => (int)e.Sequence));
        }
        finally
        {
            await DisposeAsync(survivor);
            await DisposeAsync(cancelled);
        }
    }

    [Fact]
    public async Task Ring_buffer_bounded_to_last_thousand_events()
    {
        var hub = new EventHub();
        const int published = 1200;
        for (var i = 1; i <= published; i++)
            await hub.PublishAsync("run-1", "step.output", new { i });

        var (snapshot, _) = await SubscribeUntilSnapshot(hub, "run-1");
        var buffered = snapshot.Where(e => e.Type != EventHub.SnapshotComplete).ToList();

        Assert.Equal(EventHub.BufferLimit, buffered.Count);
        Assert.Equal(Enumerable.Range(published - EventHub.BufferLimit + 1, EventHub.BufferLimit), buffered.Select(e => (int)e.Sequence));
    }

    [Fact]
    public async Task RemoveRun_completes_subscribers_and_cleans_up()
    {
        var hub = new EventHub();
        await hub.PublishAsync("run-1", "run.started", new { });

        var (snapshot, events) = await SubscribeUntilSnapshot(hub, "run-1");
        Assert.Single(snapshot.Where(e => e.Type != EventHub.SnapshotComplete));

        hub.RemoveRun("run-1");

        Assert.False(await events.MoveNextAsync());
        await DisposeAsync(events);
    }
}
