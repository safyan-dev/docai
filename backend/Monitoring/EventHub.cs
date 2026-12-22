using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;

namespace RagLab.Monitoring;

/// <summary>
/// FR-07 slice 1: per-run event hub. Publishes run events to a bounded buffer per run
/// (for late-subscriber snapshots) and fans out live to all current SSE subscribers.
/// Isolated per run id; the caller decides when a run is ended via <see cref="RemoveRun"/>.
/// </summary>
public sealed class EventHub
{
    public const string SnapshotComplete = "snapshot.complete";
    public const int BufferLimit = 1000;

    sealed class RunState
    {
        public readonly object Lock = new();
        public readonly Queue<EventEnvelope> Buffer = new();
        public readonly List<ChannelWriter<EventEnvelope>> Subscribers = [];
        public long Sequence;
    }

    readonly ConcurrentDictionary<string, RunState> runs = new(StringComparer.Ordinal);

    public ValueTask PublishAsync(string runId, string type, object? payload = null, CancellationToken cancellationToken = default)
    {
        var state = runs.GetOrAdd(runId, static _ => new RunState());
        lock (state.Lock)
        {
            state.Sequence++;
            var envelope = new EventEnvelope(
                runId,
                state.Sequence,
                type,
                JsonSerializer.SerializeToElement(payload),
                DateTimeOffset.UtcNow);

            state.Buffer.Enqueue(envelope);
            while (state.Buffer.Count > BufferLimit)
                state.Buffer.Dequeue();

            foreach (var subscriber in state.Subscribers)
                subscriber.TryWrite(envelope);
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Snapshot-then-live: first replays the buffered history in sequence order followed by
    /// a snapshot.complete marker, then all events published from that point on.
    /// </summary>
    public async IAsyncEnumerable<EventEnvelope> SubscribeAsync(string runId, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var state = runs.GetOrAdd(runId, static _ => new RunState());
        var channel = Channel.CreateUnbounded<EventEnvelope>();

        lock (state.Lock)
        {
            foreach (var buffered in state.Buffer)
                channel.Writer.TryWrite(buffered);

            channel.Writer.TryWrite(new EventEnvelope(
                runId, 0, SnapshotComplete, JsonSerializer.SerializeToElement<object?>(null), DateTimeOffset.UtcNow));

            state.Subscribers.Add(channel.Writer);
        }

        try
        {
            await foreach (var envelope in channel.Reader.ReadAllAsync(cancellationToken))
                yield return envelope;
        }
        finally
        {
            lock (state.Lock)
                state.Subscribers.Remove(channel.Writer);
        }
    }

    /// <summary>Cleanup hook for ended runs: completes all subscribers and drops the run's buffer.</summary>
    public void RemoveRun(string runId)
    {
        if (!runs.TryRemove(runId, out var state))
            return;

        lock (state.Lock)
        {
            foreach (var subscriber in state.Subscribers)
                subscriber.TryComplete();
        }
    }
}
