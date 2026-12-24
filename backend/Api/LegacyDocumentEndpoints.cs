using DocAI.Documents;
using DocAI.Search;

namespace DocAI.Api;

/// <summary>Single-file upload and global doc catalog used by eval harness and chunk inspection UI.</summary>
internal static class LegacyDocumentEndpoints
{
    internal static void Map(WebApplication app)
    {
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
    }
}