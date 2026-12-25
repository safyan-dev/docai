using System.Text.Json;
using DocAI.Memory;
using DocAI.Orchestration;

namespace DocAI.Api;

internal static class ReportEndpoints
{
    internal static void Map(WebApplication app)
    {
        app.MapPost("/api/sessions/{sessionId}/report", async (
            string sessionId,
            ReportRequest body,
            HttpResponse res,
            IReportPipeline pipeline,
            ISessionDeliverableStore deliverables,
            ISessionStore sessions,
            CancellationToken ct) =>
        {
            if (string.IsNullOrWhiteSpace(body.Message)) return Results.BadRequest("message is required");

            sessions.EnsureTitle(sessionId, body.Message);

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

                    await res.WriteAsync($"data: {JsonSerializer.Serialize(payload, DocAIJson.Web)}\n\n", ct);
                    await res.Body.FlushAsync(ct);
                }
            }
            catch (Exception exception)
            {
                await res.WriteAsync(
                    $"data: {JsonSerializer.Serialize(new { type = "error", message = exception.Message }, DocAIJson.Web)}\n\n",
                    ct);
            }

            return Results.Empty;
        });
    }
}

internal sealed record ReportRequest(string Message, string? MessageId = null);