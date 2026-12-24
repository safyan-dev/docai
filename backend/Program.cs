using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using DocAI.DependencyInjection;
using DocAI.Documents;
using DocAI.Llm;
using DocAI.Memory;
using DocAI.Monitoring;
using DocAI.Orchestration;
using DocAI.Rag;
using DocAI.Search;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddDocAI(builder.Configuration);
builder.Services.AddHealthChecks();
builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.AllowAnyOrigin().AllowAnyHeader().AllowAnyMethod()));
var app = builder.Build();

app.Use(async (context, next) =>
{
    var stopwatch = Stopwatch.StartNew();
    try
    {
        await next();
    }
    finally
    {
        app.Logger.LogInformation(
            "{Method} {Path} -> {StatusCode} in {ElapsedMs} ms",
            context.Request.Method, context.Request.Path, context.Response.StatusCode, stopwatch.ElapsedMilliseconds);
    }
});

app.UseExceptionHandler(errorApp => errorApp.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    context.Response.StatusCode = StatusCodes.Status500InternalServerError;
    await context.Response.WriteAsJsonAsync(new { error = error?.Message ?? "Unexpected server error" });
}));

app.UseCors();

var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);

app.MapGet("/api/docs", (IVectorStore store) => store.GetDocuments());
app.MapGet("/api/docs/{id}/chunks", (string id, IVectorStore store) =>
    store.GetChunks(id) is { } document
        ? Results.Ok(document)
        : Results.NotFound(new { error = "Document not found" }));
app.MapDelete("/api/docs/{id}", (string id, IVectorStore store) =>
{
    if (store.GetChunks(id) is null) return Results.NotFound(new { error = "Document not found" });
    store.Remove(id);
    return Results.NoContent();
});

app.MapPost("/api/docs", async (HttpRequest req, IDocumentIngestionService ingestion) =>
{
    IFormCollection form;
    try
    {
        form = await req.ReadFormAsync();
    }
    catch (Exception)
    {
        return Results.BadRequest("No file");
    }

    var file = form.Files.FirstOrDefault();
    if (file is null) return Results.BadRequest("No file");

    var sessionId = form["sessionId"].FirstOrDefault();
    if (string.IsNullOrWhiteSpace(sessionId))
        sessionId = DocumentSessionKeys.UnscopedUpload;

    var result = await ingestion.IngestAsync(file, sessionId);
    if (result.Error is not null) return Results.BadRequest(result.Error);

    return Results.Ok(new { id = result.Id, name = result.Name, chunks = result.ChunkCount });
});

app.MapGet("/api/sessions", (IChatSessionRepository sessions) => Results.Ok(sessions.List()));

app.MapPost("/api/sessions", (IChatSessionRepository sessions) => Results.Ok(new { id = sessions.Create() }));

app.MapGet("/api/sessions/{sessionId}", (string sessionId, IChatSessionRepository sessions) =>
{
    var detail = sessions.GetDetail(sessionId);
    return detail is null ? Results.NotFound() : Results.Ok(detail);
});

app.MapGet("/api/sessions/{sessionId}/documents", (string sessionId, IDocumentRepository documents) =>
{
    if (string.IsNullOrWhiteSpace(sessionId)) return Results.BadRequest("sessionId is required");

    return Results.Ok(documents.GetSessionDocuments(sessionId).Select(document => new
    {
        id = document.Id,
        name = document.Name,
        chunks = document.Chunks,
        uploadedAt = document.UploadedAt,
        status = document.Status.ToString().ToLowerInvariant(),
        error = document.ErrorMessage,
        injectionFindings = Array.Empty<object>(),
    }));
});

app.MapPost("/api/sessions/{sessionId}/documents", async (
    string sessionId,
    HttpRequest req,
    IDocumentIngestionService ingestion,
    CancellationToken ct) =>
{
    IFormCollection form;
    try
    {
        form = await req.ReadFormAsync(ct);
    }
    catch (Exception)
    {
        return Results.BadRequest("No files");
    }

    var files = form.Files.ToList();
    if (files.Count == 0) return Results.BadRequest("No files");

    var results = await ingestion.IngestBatchAsync(sessionId, files, ct);
    return Results.Ok(new
    {
        documents = results.Select(result => new
        {
            id = result.Id,
            name = result.Name,
            chunks = result.ChunkCount,
            status = result.Status.ToString().ToLowerInvariant(),
            error = result.Error,
            injectionFindings = result.InjectionFindings,
        }),
    });
});

app.MapGet("/api/sessions/{sessionId}/reports/{reportId}/deliverable", async (
    string sessionId,
    string reportId,
    ISessionDeliverableStore deliverables,
    CancellationToken ct) =>
{
    var deliverable = await deliverables.GetByReportIdAsync(reportId, ct);
    if (deliverable is null || !string.Equals(deliverable.SessionId, sessionId, StringComparison.Ordinal))
        return Results.NotFound();

    return Results.Ok(SessionDeliverableResponse(deliverable));
});

app.MapGet("/api/sessions/{sessionId}/deliverables/latest", async (
    string sessionId,
    string? messageId,
    ISessionDeliverableStore deliverables,
    CancellationToken ct) =>
{
    var deliverable = await deliverables.GetLatestAsync(sessionId, messageId, ct);
    return deliverable is null ? Results.NotFound() : Results.Ok(SessionDeliverableResponse(deliverable));
});

app.MapPost("/api/sessions/{sessionId}/report", async (
    string sessionId,
    ReportReq body,
    HttpResponse res,
    IReportPipeline pipeline,
    ISessionDeliverableStore deliverables,
    CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(body.Message)) return Results.BadRequest("message is required");

    var reportId = Guid.NewGuid().ToString("N");
    res.ContentType = "text/event-stream";
    try
    {
        await foreach (var reportEvent in pipeline.RunAsync(sessionId, body.Message, ct))
        {
            object payload;
            if (reportEvent is ReportDoneEvent done)
            {
                await deliverables.SaveAsync(
                    new SessionDeliverableRecord(
                        reportId,
                        sessionId,
                        body.MessageId,
                        done.Title,
                        "markdown",
                        done.Markdown,
                        done.ReferencesJson,
                        DateTimeOffset.UtcNow),
                    ct);
                payload = new { type = "done", reportId, markdown = done.Markdown };
            }
            else
            {
                payload = reportEvent switch
                {
                    ReportStageProgressEvent stage => new
                    {
                        type = "stage",
                        stage = stage.Stage.ToString().ToLowerInvariant(),
                        complete = stage.Complete,
                        elapsedMs = stage.ElapsedMs,
                    },
                    ReportErrorEvent error => new { type = "error", message = error.Message },
                    _ => new { type = "error", message = "unknown report event" },
                };
            }

            await res.WriteAsync($"data: {JsonSerializer.Serialize(payload, json)}\n\n", ct);
            await res.Body.FlushAsync(ct);
        }
    }
    catch (Exception exception)
    {
        await res.WriteAsync(
            $"data: {JsonSerializer.Serialize(new { type = "error", message = exception.Message }, json)}\n\n",
            ct);
    }

    return Results.Empty;
});

app.MapPost("/api/chat", async (ChatReq body, HttpResponse res, IRagPipeline pipeline, IIntentClassifier classifier, CancellationToken ct) =>
{
    if (classifier.Classify(body.Message) == ChatIntent.Report)
        return Results.Conflict(new { intent = "report" });

    res.ContentType = "text/event-stream";
    try
    {
        await foreach (var ev in pipeline.RunAsync(body.SessionId, body.Message, ct, body.DocumentIds))
        {
            await res.WriteAsync($"data: {JsonSerializer.Serialize((object)ev, json)}\n\n", ct);
            await res.Body.FlushAsync(ct);
        }
    }
    catch (Exception e)
    {
        await res.WriteAsync($"data: {JsonSerializer.Serialize(new { type = "error", message = e.Message }, json)}\n\n", ct);
    }

    return Results.Empty;
});

app.MapGet("/api/runs/{runId}/events", async (string runId, HttpResponse res, EventHub hub, CancellationToken ct) =>
{
    res.ContentType = "text/event-stream";
    await foreach (var envelope in hub.SubscribeAsync(runId, ct))
    {
        await res.WriteAsync($"data: {JsonSerializer.Serialize(envelope, json)}\n\n", ct);
        await res.Body.FlushAsync(ct);
    }
});

app.MapGet("/", () => Results.Redirect("/health"));
app.MapHealthChecks("/health");

app.MapPost("/api/tasks", async (CreateTaskReq body, IPlanner planner, IPlanStore store, CancellationToken ct) =>
{
    if (string.IsNullOrWhiteSpace(body.Task))
        return Results.BadRequest(new { error = "task is required" });

    try
    {
        var plan = await planner.CreatePlanAsync(body.Task, body.DocumentIds, ct);
        var record = await store.SaveAsync(plan, ct);
        return Results.Created($"/api/tasks/{record.Id}", new { planId = record.Id, plan });
    }
    catch (PlannerException ex) when (ex.Kind == PlannerFailureKind.Parse)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status502BadGateway);
    }
    catch (PlannerException ex)
    {
        return Results.BadRequest(new { error = ex.Message });
    }
});

// T-13: plan approval gate, driven by PlanStateMachine's legal edge set.
app.MapPost("/api/plans/{id}/submit", async (string id, IPlanStore store, CancellationToken ct) =>
{
    var record = await store.GetAsync(id, ct);
    if (record is null) return Results.NotFound(new { error = "Plan not found" });

    try
    {
        PlanStateMachine.Submit(record.ToApprovalRecord(), DateTimeOffset.UtcNow);
        await store.UpdateStatusAsync(id, PlanStatus.AwaitingApproval, cancellationToken: ct);
        return Results.Ok(new { id, status = "awaiting_approval" });
    }
    catch (PlanTransitionException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
    }
});

app.MapPost("/api/plans/{id}/approve", async (string id, ApprovePlanReq? body, IPlanStore store, CancellationToken ct) =>
{
    var record = await store.GetAsync(id, ct);
    if (record is null) return Results.NotFound(new { error = "Plan not found" });

    try
    {
        var approved = PlanStateMachine.Approve(record.ToApprovalRecord(), body?.ApprovedBy ?? "anonymous", DateTimeOffset.UtcNow);
        await store.UpdateStatusAsync(id, PlanStatus.Approved, approved.ApprovedBy, approved.ApprovedAtUtc, ct);
        return Results.Ok(new { id, status = "approved", approvedBy = approved.ApprovedBy });
    }
    catch (PlanTransitionException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
    }
    catch (PlanApprovalValidationException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
    }
});

app.MapPost("/api/plans/{id}/discard", async (string id, IPlanStore store, CancellationToken ct) =>
{
    var record = await store.GetAsync(id, ct);
    if (record is null) return Results.NotFound(new { error = "Plan not found" });

    try
    {
        PlanStateMachine.Discard(record.ToApprovalRecord(), DateTimeOffset.UtcNow);
        await store.UpdateStatusAsync(id, PlanStatus.Discarded, cancellationToken: ct);
        return Results.Ok(new { id, status = "discarded" });
    }
    catch (PlanTransitionException ex)
    {
        return Results.Json(new { error = ex.Message }, statusCode: StatusCodes.Status409Conflict);
    }
});

// Only an approved plan can start a run — the state machine's terminal approval state.
app.MapPost("/api/plans/{id}/runs", async (string id, IPlanStore plans, IRunStore runs, RunQueue queue, CancellationToken ct) =>
{
    var record = await plans.GetAsync(id, ct);
    if (record is null) return Results.NotFound(new { error = "Plan not found" });

    if (record.Status is not PlanStatus.Approved)
        return Results.Json(
            new { error = $"plan {id} is {PlanApi.Camel(record.Status)}; only an approved plan can be run" },
            statusCode: StatusCodes.Status409Conflict);

    var run = await runs.CreateRunAsync(id, ct);
    queue.TryEnqueue(run.Id);
    return Results.Created($"/api/runs/{run.Id}", new { runId = run.Id, status = "pending" });
});

app.MapGet("/api/runs", async (IRunStore runs, IRunCostEstimator costEstimator, string? status, CancellationToken ct) =>
{
    RunStatus? parsed = null;
    if (status is not null)
    {
        if (!Enum.TryParse(status, ignoreCase: true, out RunStatus value))
            return Results.BadRequest(new { error = $"unknown run status '{status}'" });
        parsed = value;
    }

    var list = await runs.ListRunsAsync(parsed, ct);
    return Results.Ok(list.Select(run => new
    {
        id = run.Id,
        planId = run.PlanId,
        status = PlanApi.Camel(run.Status),
        error = run.Error,
        startedAt = run.StartedAtUtc,
        finishedAt = run.FinishedAtUtc,
        promptTokens = run.PromptTokens,
        completionTokens = run.CompletionTokens,
        createdAt = run.CreatedAtUtc,
        // T-23 rollups: duration derived from persisted timestamps; USD figure is an estimate.
        durationMs = RunMetrics.DurationMs(run.StartedAtUtc, run.FinishedAtUtc),
        estimatedCostUsd = costEstimator.EstimatedCostUsd(run.PromptTokens, run.CompletionTokens),
    }));
});

app.MapGet("/api/runs/{id}", async (string id, IRunStore runs, IRunCostEstimator costEstimator, CancellationToken ct) =>
{
    var run = await runs.GetRunAsync(id, ct);
    if (run is null) return Results.NotFound(new { error = "Run not found" });

    var executions = await runs.GetExecutionsAsync(id, ct);
    return Results.Ok(new
    {
        id = run.Id,
        planId = run.PlanId,
        status = PlanApi.Camel(run.Status),
        error = run.Error,
        startedAt = run.StartedAtUtc,
        finishedAt = run.FinishedAtUtc,
        promptTokens = run.PromptTokens,
        completionTokens = run.CompletionTokens,
        createdAt = run.CreatedAtUtc,
        // T-23 rollups: durations derived from persisted timestamps; USD figure is an estimate.
        durationMs = RunMetrics.DurationMs(run.StartedAtUtc, run.FinishedAtUtc),
        estimatedCostUsd = costEstimator.EstimatedCostUsd(run.PromptTokens, run.CompletionTokens),
        executions = executions.Select(execution => new
        {
            id = execution.Id,
            stepId = execution.StepId,
            agent = PlanApi.Camel(execution.Agent),
            instruction = execution.Instruction,
            status = PlanApi.Camel(execution.Status),
            attempt = execution.Attempt,
            output = execution.Output,
            startedAt = execution.StartedAtUtc,
            finishedAt = execution.FinishedAtUtc,
            promptTokens = execution.PromptTokens,
            completionTokens = execution.CompletionTokens,
            durationMs = RunMetrics.DurationMs(execution.StartedAtUtc, execution.FinishedAtUtc),
        }),
    });
});

// T-13: cancel (CAS pending|running -> cancelled). T-19: after the transition wins,
// fire the run's abort signal so the worker's in-flight attempt stops at the step
// boundary, then publish run.cancelled exactly once (the CAS guarantees uniqueness).
// Idempotency: a second cancel — or a cancel of any terminal run — keeps T-13's 409.
app.MapPost("/api/runs/{id}/cancel", async (
    string id, IRunStore runs, EventHub hub, RunCancellationRegistry cancellations, CancellationToken ct) =>
{
    var run = await runs.GetRunAsync(id, ct);
    if (run is null) return Results.NotFound(new { error = "Run not found" });

    if (!await runs.CancelRunAsync(id, ct))
        return Results.Json(
            new { error = $"run {id} is {PlanApi.Camel(run.Status)}; only a pending or running run can be cancelled" },
            statusCode: StatusCodes.Status409Conflict);

    cancellations.Cancel(id);
    await hub.PublishAsync(id, "run.cancelled", cancellationToken: ct);

    return Results.Ok(new { id, status = "cancelled" });
});

// T-20: the completed run's consolidated deliverable.
static async Task<DeliverableRecord?> CompletedRunDeliverableAsync(string runId, IRunStore runs, IDeliverableStore deliverables, CancellationToken ct)
{
    var run = await runs.GetRunAsync(runId, ct);
    if (run is null || run.Status is not RunStatus.Completed)
        return null;

    return await deliverables.GetByRunIdAsync(runId, ct);
}

static object SessionDeliverableResponse(SessionDeliverableRecord deliverable) => new
{
    reportId = deliverable.ReportId,
    sessionId = deliverable.SessionId,
    messageId = deliverable.MessageId,
    title = deliverable.Title,
    format = deliverable.Format,
    markdown = deliverable.ContentMd,
    referencesJson = deliverable.ReferencesJson,
    createdAt = deliverable.CreatedAtUtc,
};

app.MapGet("/api/runs/{id}/deliverable", async (string id, IRunStore runs, IDeliverableStore deliverables, CancellationToken ct) =>
{
    var deliverable = await CompletedRunDeliverableAsync(id, runs, deliverables, ct);
    if (deliverable is null) return Results.NotFound(new { error = "Deliverable not found" });

    var references = JsonSerializer.Deserialize<DeliverableReferences>(deliverable.ReferencesJson, json);
    return Results.Ok(new
    {
        runId = deliverable.RunId,
        title = deliverable.Title,
        format = deliverable.Format,
        content = deliverable.ContentMd,
        references = references?.Sources,
        verification = references?.Verification,
    });
});

app.MapGet("/api/runs/{id}/deliverable/download", async (string id, IRunStore runs, IDeliverableStore deliverables, CancellationToken ct) =>
{
    var deliverable = await CompletedRunDeliverableAsync(id, runs, deliverables, ct);
    if (deliverable is null) return Results.NotFound(new { error = "Deliverable not found" });

    var references = JsonSerializer.Deserialize<DeliverableReferences>(deliverable.ReferencesJson, json);
    var markdown = new StringBuilder(deliverable.ContentMd);
    markdown.AppendLine();
    markdown.AppendLine();
    markdown.AppendLine("## References");
    if (references is not null)
        foreach (var source in references.Sources)
        {
            var citedBy = source.CitedBy.Count == 0 ? "never cited" : $"cited by claims {string.Join(", ", source.CitedBy)}";
            markdown.AppendLine($"[{source.N}] {source.DocName} (chunk {source.ChunkIndex}) — {citedBy}");
        }

    return Results.Text(markdown.ToString(), "text/markdown", Encoding.UTF8);
});

app.Run("http://localhost:5080");
record ChatReq(string SessionId, string Message, string[]? DocumentIds = null);

record ReportReq(string Message, string? MessageId = null);
record CreateTaskReq(string Task, string[]? DocumentIds = null);
record ApprovePlanReq(string? ApprovedBy = null);

static class PlanApi
{
    public static string Camel(Enum value) => JsonNamingPolicy.CamelCase.ConvertName(value.ToString());
}

public partial class Program { }
