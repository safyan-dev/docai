using System.Collections.Concurrent;
using DocAI.Documents;
using DocAI.Search;

namespace DocAI.UnitTests;

public sealed class IngestOrchestratorTests
{
    [Fact]
    public async Task IngestBatch_marks_every_file_ready_when_workers_succeed()
    {
        var store = new RecordingIngestStore();
        var orchestrator = new IngestOrchestrator(store, new FakeIngestWorker(), maxConcurrency: 2);
        var files = Enumerable.Range(0, 3).Select(i => new IngestFile($"doc{i}.txt", $"text {i}")).ToList();

        var results = await orchestrator.IngestBatchAsync("batch-ok", files);

        Assert.Equal(3, results.Count);
        Assert.All(results, result => Assert.Null(result.Error));
        Assert.Equal(3, store.ReadyCount);
        Assert.Equal(3, store.QueuedCount);
        Assert.Equal(3, store.ProcessingCount);
    }

    [Fact]
    public async Task IngestBatch_failure_on_one_file_does_not_block_others()
    {
        var store = new RecordingIngestStore();
        var worker = new FakeIngestWorker { FailNames = new HashSet<string>(StringComparer.Ordinal) { "bad.txt" } };
        var orchestrator = new IngestOrchestrator(store, worker, maxConcurrency: 3);
        var files = new[]
        {
            new IngestFile("good1.txt", "ok"),
            new IngestFile("bad.txt", "nope"),
            new IngestFile("good2.txt", "ok"),
        };

        var results = await orchestrator.IngestBatchAsync("batch-partial", files);

        Assert.Equal(2, results.Count(result => result.Error is null));
        Assert.Single(results, result => result.Error == "worker failed");
        Assert.Equal(2, store.ReadyCount);
        Assert.Equal(1, store.FailedCount);
    }

    [Fact]
    public async Task IngestBatch_respects_max_concurrency()
    {
        var store = new RecordingIngestStore();
        var worker = new ConcurrencyTrackingWorker();
        var orchestrator = new IngestOrchestrator(store, worker, maxConcurrency: 2);
        var files = Enumerable.Range(0, 4).Select(i => new IngestFile($"slow{i}.txt", "x")).ToList();

        await orchestrator.IngestBatchAsync("batch-slow", files);

        Assert.Equal(2, worker.PeakParallelism);
    }

    sealed class FakeIngestWorker : IIngestWorker
    {
        public HashSet<string> FailNames { get; init; } = new(StringComparer.Ordinal);

        public Task<IngestWorkerResult> ProcessAsync(
            string sessionId,
            string documentId,
            IngestFile file,
            CancellationToken cancellationToken)
        {
            if (FailNames.Contains(file.FileName))
                return Task.FromResult(new IngestWorkerResult("worker failed", null));
            return Task.FromResult(new IngestWorkerResult(null, [new Chunk(documentId, file.FileName, 0, file.Text, [1f, 0f])]));
        }
    }

    sealed class ConcurrencyTrackingWorker : IIngestWorker
    {
        int inFlight;
        int peakParallelism;
        public int PeakParallelism => peakParallelism;

        public async Task<IngestWorkerResult> ProcessAsync(
            string sessionId,
            string documentId,
            IngestFile file,
            CancellationToken cancellationToken)
        {
            var current = Interlocked.Increment(ref inFlight);
            UpdatePeak(current);
            try
            {
                await Task.Delay(40, cancellationToken);
                return new IngestWorkerResult(null, [new Chunk(documentId, file.FileName, 0, file.Text, [1f, 0f])]);
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        void UpdatePeak(int current)
        {
            int old;
            do
            {
                old = peakParallelism;
                if (current <= old) return;
            } while (Interlocked.CompareExchange(ref peakParallelism, current, old) != old);
        }
    }

    sealed class RecordingIngestStore : ISessionDocumentIngestStore
    {
        int queuedCount;
        int processingCount;
        int readyCount;
        int failedCount;
        int nextId;

        public int QueuedCount => queuedCount;
        public int ProcessingCount => processingCount;
        public int ReadyCount => readyCount;
        public int FailedCount => failedCount;

        public string BeginIngest(string sessionId, string fileName)
        {
            Interlocked.Increment(ref queuedCount);
            return $"id-{Interlocked.Increment(ref nextId)}";
        }

        public void MarkProcessing(string documentId) => Interlocked.Increment(ref processingCount);

        public void CompleteIngest(string documentId, IEnumerable<Chunk> chunks) =>
            Interlocked.Increment(ref readyCount);

        public void FailIngest(string documentId, string error) =>
            Interlocked.Increment(ref failedCount);
    }
}