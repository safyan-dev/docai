using System.Collections.Concurrent;

namespace DocAI.Orchestration;

/// <summary>
/// T-19: per-run cancellation signal linking POST /api/runs/{id}/cancel to the worker's
/// in-flight step attempt. The worker registers the run while it holds it (one source per
/// processing); the endpoint fires the signal right after the store CAS transitioned the
/// run to cancelled, so the in-flight attempt's linked token aborts at the step boundary.
/// Cancelling an unregistered (or already released) run is a no-op; repeated cancels are
/// idempotent; entries are disposed when the worker releases the run.
/// </summary>
public sealed class RunCancellationRegistry
{
    readonly ConcurrentDictionary<string, CancellationTokenSource> sources = new(StringComparer.Ordinal);

    /// <summary>Registers (or re-uses) the cancellation source for a run; returns its token.</summary>
    public CancellationToken Register(string runId)
    {
        var source = sources.GetOrAdd(runId, static _ => new CancellationTokenSource());
        return source.Token;
    }

    /// <summary>Fires the abort signal for a run. No-op when the run is not registered.</summary>
    public void Cancel(string runId)
    {
        if (sources.TryGetValue(runId, out var source))
        {
            try
            {
                source.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // The worker released the run concurrently; nothing left to abort.
            }
        }
    }

    /// <summary>Releases (and disposes) the run's cancellation source when the worker stops holding the run.</summary>
    public void Complete(string runId)
    {
        if (sources.TryRemove(runId, out var source)) source.Dispose();
    }
}
