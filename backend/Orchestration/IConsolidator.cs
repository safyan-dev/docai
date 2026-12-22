using Microsoft.Extensions.Logging;
using RagLab.Llm;
using RagLab.Monitoring;
using RagLab.Search;

namespace RagLab.Orchestration;

/// <summary>
/// Final consolidation step (T-20): when a run finishes, its step outputs are turned
/// into one verified deliverable and persisted. No-op for unknown, non-completed or
/// already-consolidated runs, so repeated invocations never duplicate.
/// </summary>
public interface IConsolidator
{
    Task ConsolidateAsync(string runId, CancellationToken cancellationToken = default);
}

/// <summary>
/// Gathers the completed run's step outputs plus the sources pool (the run's document
/// scope, or every uploaded document when the plan declares none), builds the report
/// through <see cref="DeliverableBuilder"/> over the chat client, persists the
/// deliverable and publishes a "deliverable" event.
/// </summary>
public sealed class ReportConsolidator(
    IRunStore runStore,
    IPlanStore planStore,
    IDeliverableStore deliverableStore,
    IDocumentRepository documents,
    IChatClient chatClient,
    EventHub eventHub,
    ILogger<ReportConsolidator> logger) : IConsolidator
{
    public async Task ConsolidateAsync(string runId, CancellationToken cancellationToken = default)
    {
        var run = await runStore.GetRunAsync(runId, cancellationToken);
        if (run is null || run.Status is not RunStatus.Completed) return;

        if (await deliverableStore.GetByRunIdAsync(runId, cancellationToken) is not null) return;

        var planRecord = await planStore.GetAsync(run.PlanId, cancellationToken);
        if (planRecord is null)
        {
            logger.LogWarning("Run {RunId} references unknown plan {PlanId}; skipping deliverable consolidation", runId, run.PlanId);
            return;
        }

        var executions = await runStore.GetExecutionsAsync(runId, cancellationToken);
        var stepOutputs = executions
            .Where(execution => execution.Status is ExecutionStatus.Succeeded && !string.IsNullOrWhiteSpace(execution.Output))
            .Select(execution => new StepOutput(execution.StepId, execution.Agent, execution.Output!))
            .ToList();

        var goal = planRecord.Plan.Goal;
        var deliverableTitle = planRecord.Plan.Deliverable?.Title;
        var deliverableFormat = planRecord.Plan.Deliverable?.Format;

        var content = await DeliverableBuilder.BuildAsync(
            goal,
            string.IsNullOrWhiteSpace(deliverableTitle) ? goal : deliverableTitle,
            string.IsNullOrWhiteSpace(deliverableFormat) ? "report" : deliverableFormat,
            stepOutputs,
            CollectSources(planRecord, documents),
            chatClient,
            cancellationToken);

        var saved = await deliverableStore.SaveAsync(new DeliverableRecord(
            RunId: runId,
            Title: content.Title,
            Format: content.Format,
            ContentMd: content.ContentMd,
            ReferencesJson: content.ReferencesJson,
            CreatedAtUtc: DateTimeOffset.UtcNow), cancellationToken);

        await eventHub.PublishAsync(
            runId, "deliverable", new { title = saved.Title, format = saved.Format }, cancellationToken);
    }

    /// <summary>The verification context: the plan's document scope, or every uploaded document when the plan declares none.</summary>
    static IReadOnlyList<SourceRef> CollectSources(PlanRecord planRecord, IDocumentRepository documents)
    {
        var documentIds = planRecord.Plan.Steps?
            .SelectMany(step => step.InputScope?.DocumentIds ?? [])
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct()
            .ToList() ?? [];
        if (documentIds.Count == 0)
            documentIds = [.. documents.GetDocuments().Select(document => document.Id)];

        List<SourceRef> sources = [];
        var number = 1;
        foreach (var documentId in documentIds)
        {
            var chunks = documents.GetChunks(documentId);
            if (chunks is null) continue;

            foreach (var chunk in chunks.Chunks)
                sources.Add(new SourceRef(number++, documentId, chunks.Name, chunk.Index, chunk.Text));
        }

        return sources;
    }
}
