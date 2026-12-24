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

app.MapGet("/", () => Results.Redirect("/health"));
app.MapHealthChecks("/health");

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

app.Run("http://localhost:5080");
record ChatReq(string SessionId, string Message, string[]? DocumentIds = null);

record ReportReq(string Message, string? MessageId = null);

public partial class Program { }
