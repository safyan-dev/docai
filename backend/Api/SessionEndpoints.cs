using DocAI.Documents;
using DocAI.Memory;
using DocAI.Search;

namespace DocAI.Api;

internal static class SessionEndpoints
{
    internal static void Map(WebApplication app)
    {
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

            return Results.Ok(DeliverableResponses.Map(deliverable));
        });

        app.MapGet("/api/sessions/{sessionId}/deliverables/latest", async (
            string sessionId,
            string? messageId,
            ISessionDeliverableStore deliverables,
            CancellationToken ct) =>
        {
            var deliverable = await deliverables.GetLatestAsync(sessionId, messageId, ct);
            return deliverable is null ? Results.NotFound() : Results.Ok(DeliverableResponses.Map(deliverable));
        });
    }
}

internal static class DeliverableResponses
{
    internal static object Map(SessionDeliverableRecord deliverable) => new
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
}