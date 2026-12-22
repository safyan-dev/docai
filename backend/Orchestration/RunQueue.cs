using System.Threading.Channels;

namespace RagLab.Orchestration;

/// <summary>
/// Queue of run ids awaiting pickup. POST /api/plans/{id}/runs enqueues here and
/// <see cref="RunWorker"/> drains it; worker startup also enqueues pending runs so
/// nothing is stranded by a process restart. Claim races are resolved by the
/// optimistic CAS in <see cref="IRunStore.ClaimRunAsync"/>, so enqueueing a run id
/// that has meanwhile been claimed, cancelled, or completed is harmless.
/// </summary>
public sealed class RunQueue
{
    readonly Channel<string> channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions
    {
        SingleReader = false,
        SingleWriter = false,
    });

    public bool TryEnqueue(string runId) => channel.Writer.TryWrite(runId);

    public bool TryRead(out string runId)
    {
        if (channel.Reader.TryRead(out var read))
        {
            runId = read;
            return true;
        }
        runId = "";
        return false;
    }
}
