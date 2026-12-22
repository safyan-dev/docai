using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Diagnostics;
using RagLab.DependencyInjection;
using RagLab.Documents;
using RagLab.Llm;
using RagLab.Monitoring;
using RagLab.Orchestration;
using RagLab.Rag;
using RagLab.Search;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddRagLab(builder.Configuration);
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

    var result = await ingestion.IngestAsync(file);
    if (result.Error is not null) return Results.BadRequest(result.Error);

    return Results.Ok(new { id = result.Id, name = result.Name, chunks = result.ChunkCount });
});

app.MapPost("/api/chat", async (ChatReq body, HttpResponse res, IRagPipeline pipeline, CancellationToken ct) =>
{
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

app.Run("http://localhost:5080");
record ChatReq(string SessionId, string Message, string[]? DocumentIds = null);
record CreateTaskReq(string Task, string[]? DocumentIds = null);

public partial class Program { }
