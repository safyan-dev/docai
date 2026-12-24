using System.Text.Json;
using DocAI.Rag;

namespace DocAI.Api;

internal static class ChatEndpoints
{
    internal static void Map(WebApplication app)
    {
        app.MapPost("/api/chat", async (ChatRequest body, HttpResponse res, IRagPipeline pipeline, IIntentClassifier classifier, CancellationToken ct) =>
        {
            if (classifier.Classify(body.Message) == ChatIntent.Report)
                return Results.Conflict(new { intent = "report" });

            res.ContentType = "text/event-stream";
            try
            {
                await foreach (var ev in pipeline.RunAsync(body.SessionId, body.Message, ct, body.DocumentIds))
                {
                    await res.WriteAsync($"data: {JsonSerializer.Serialize((object)ev, DocAIJson.Web)}\n\n", ct);
                    await res.Body.FlushAsync(ct);
                }
            }
            catch (Exception e)
            {
                await res.WriteAsync($"data: {JsonSerializer.Serialize(new { type = "error", message = e.Message }, DocAIJson.Web)}\n\n", ct);
            }

            return Results.Empty;
        });
    }
}

internal sealed record ChatRequest(string SessionId, string Message, string[]? DocumentIds = null);