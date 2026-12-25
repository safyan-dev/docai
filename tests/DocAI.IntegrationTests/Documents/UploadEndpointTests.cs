using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Guardrails;
using DocAI.Llm;
using DocAI.Search;

namespace DocAI.IntegrationTests;

public sealed class RecordingEmbeddingClient(IEmbeddingClient inner) : IEmbeddingClient
{
    public List<int> BatchSizes { get; } = [];
    public int CallCount => BatchSizes.Count;

    public async Task<float[][]> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken = default)
    {
        BatchSizes.Add(texts.Count);
        return await inner.EmbedAsync(texts, cancellationToken);
    }
}

[Collection("Integration")]
public sealed class UploadEndpointTests(DocAIApp app) : IAsyncLifetime
{
    sealed record UploadResult(string Id, string Name, int Chunks);

    public Task InitializeAsync() => app.ResetAsync();
    public Task DisposeAsync() => Task.CompletedTask;

    static MultipartFormDataContent FormFileContent(
        string fileName,
        string content,
        string contentType = "text/plain",
        string? sessionId = null)
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(content, Encoding.UTF8, contentType), "file", fileName);
        if (sessionId is not null)
            form.Add(new StringContent(sessionId), "sessionId");
        return form;
    }

    async Task<UploadResult> UploadAsync(string fileName, string content, string? sessionId = null)
    {
        var response = await app.Client.PostAsync("/api/docs", FormFileContent(fileName, content, sessionId: sessionId));
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<UploadResult>();
        Assert.NotNull(result);
        return result;
    }

    [Fact]
    public async Task Upload_valid_txt_persists_document_and_chunks()
    {
        const string text = "alpha paragraph about retrieval\n\nbeta paragraph about embeddings\n\ngamma paragraph about chunking";

        var response = await app.Client.PostAsync("/api/docs", FormFileContent("notes.txt", text));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var uploaded = await response.Content.ReadFromJsonAsync<UploadResult>();
        Assert.NotNull(uploaded);
        Assert.False(string.IsNullOrEmpty(uploaded.Id));
        Assert.Equal("notes.txt", uploaded.Name);
        Assert.True(uploaded.Chunks > 0);

        var docs = await app.Client.GetFromJsonAsync<List<DocumentInfo>>("/api/docs");
        var document = Assert.Single(docs!, d => d.Id == uploaded.Id);
        Assert.Equal("notes.txt", document.Name);
        Assert.True(document.Chunks > 0);

        var chunks = await app.Client.GetFromJsonAsync<DocumentChunks>($"/api/docs/{uploaded.Id}/chunks");
        Assert.NotNull(chunks);
        Assert.Equal(uploaded.Id, chunks.Id);
        Assert.Equal(uploaded.Chunks, chunks.TotalChunks);
        Assert.All(chunks.Chunks, chunk => Assert.False(string.IsNullOrWhiteSpace(chunk.Text)));
    }

    [Fact]
    public async Task Upload_pdf_returns_400_with_specific_message_and_creates_nothing()
    {
        var response = await app.Client.PostAsync("/api/docs", FormFileContent("paper.pdf", "not really a pdf", "application/pdf"));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync();
        Assert.Contains("PDF could not be parsed", message);

        var docs = await app.Client.GetFromJsonAsync<List<DocumentInfo>>("/api/docs");
        var failed = Assert.Single(docs!, d => d.Name == "paper.pdf");
        Assert.Equal(0, failed.Chunks);
    }

    [Fact]
    public async Task Upload_without_file_part_returns_400()
    {
        var response = await app.Client.PostAsync("/api/docs", new MultipartFormDataContent());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync();
        Assert.Contains("No file", message);
    }

    [Fact]
    public async Task Upload_empty_file_returns_400()
    {
        var response = await app.Client.PostAsync("/api/docs", FormFileContent("empty.txt", ""));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync();
        Assert.Contains("empty", message, StringComparison.OrdinalIgnoreCase);

        var docs = await app.Client.GetFromJsonAsync<List<DocumentInfo>>("/api/docs");
        Assert.DoesNotContain(docs!, d => d.Name == "empty.txt");
    }

    [Fact]
    public async Task Reupload_same_filename_replaces_chunks_without_duplicates()
    {
        const string firstText = "first version marker alpha: the original quick guide";
        const string secondText = "second version marker omega: the rewritten long guide";

        var first = await UploadAsync("guide.txt", firstText);
        var second = await UploadAsync("guide.txt", secondText);

        Assert.Equal(HttpStatusCode.OK, (await app.Client.GetAsync($"/api/docs/{first.Id}/chunks")).StatusCode);
        Assert.Equal(first.Id, second.Id);
        Assert.Equal(1, second.Chunks);

        var chunks = await app.Client.GetFromJsonAsync<DocumentChunks>($"/api/docs/{second.Id}/chunks");
        Assert.NotNull(chunks);
        Assert.Equal(second.Chunks, chunks.TotalChunks);
        Assert.Contains(chunks.Chunks, chunk => chunk.Text.Contains("omega"));
        Assert.DoesNotContain(chunks.Chunks, chunk => chunk.Text.Contains("alpha"));
    }

    [Fact]
    public async Task Delete_removes_document_and_cascades_chunks()
    {
        var uploaded = await UploadAsync("temporary.txt", "content that will be deleted marker zeta");

        var delete = await app.Client.DeleteAsync($"/api/docs/{uploaded.Id}");
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);

        var chunks = await app.Client.GetAsync($"/api/docs/{uploaded.Id}/chunks");
        Assert.Equal(HttpStatusCode.NotFound, chunks.StatusCode);

        var docs = await app.Client.GetFromJsonAsync<List<DocumentInfo>>("/api/docs");
        Assert.DoesNotContain(docs!, d => d.Id == uploaded.Id);
    }

    [Fact]
    public async Task Delete_unknown_id_returns_404()
    {
        var delete = await app.Client.DeleteAsync("/api/docs/doesnotexist");

        Assert.Equal(HttpStatusCode.NotFound, delete.StatusCode);
    }

    [Fact]
    public async Task Upload_sixth_document_in_session_returns_400()
    {
        const string sessionId = "upload-cap-session";
        for (var i = 0; i < SessionDocumentLimits.MaxDocumentsPerSession; i++)
            await UploadAsync($"cap{i}.txt", $"paragraph {i} about ingest caps", sessionId);

        var response = await app.Client.PostAsync(
            "/api/docs",
            FormFileContent("cap5.txt", "paragraph five should be rejected", sessionId: sessionId));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync();
        Assert.Contains(SessionDocumentCapExceededException.ErrorMessage, message);
    }

    [Fact]
    public async Task Upload_batches_embeddings_in_groups_of_at_most_20()
    {
        var before = app.Embeddings.CallCount;
        var text = string.Join("\n\n", Enumerable.Range(1, 260).Select(i => $"paragraph {i} " + new string('x', 260)));

        var uploaded = await UploadAsync("bulk.txt", text);

        var batches = app.Embeddings.BatchSizes.Skip(before).ToList();
        Assert.True(uploaded.Chunks >= 2);
        Assert.True(batches.Count >= 2, "expected more than one embedding call for a multi-batch document");
        Assert.Equal((int)Math.Ceiling(uploaded.Chunks / 20.0), batches.Count);
        Assert.All(batches, size => Assert.InRange(size, 1, 20));
    }

    sealed record BatchDocumentResult(
        string Id,
        string Name,
        int Chunks,
        string Status,
        string? Error,
        IReadOnlyList<InjectionFinding>? InjectionFindings);

    sealed record BatchUploadResponse(IReadOnlyList<BatchDocumentResult> Documents);

    static MultipartFormDataContent FormFilesContent(params (string fileName, string content)[] files)
    {
        var form = new MultipartFormDataContent();
        foreach (var (fileName, content) in files)
            form.Add(new StringContent(content, Encoding.UTF8, "text/plain"), "files", fileName);
        return form;
    }

    [Fact]
    public async Task SessionBatchUpload_accepts_multiple_txt_files_and_auto_creates_session()
    {
        const string sessionId = "batch-upload-session";
        var response = await app.Client.PostAsync(
            $"/api/sessions/{sessionId}/documents",
            FormFilesContent(("alpha.txt", "alpha paragraph"), ("beta.txt", "beta paragraph")));

        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<BatchUploadResponse>();
        Assert.NotNull(payload);
        Assert.Equal(2, payload.Documents.Count);
        Assert.All(payload.Documents, doc =>
        {
            Assert.Equal("ready", doc.Status);
            Assert.Null(doc.Error);
            Assert.True(doc.Chunks > 0);
            Assert.False(string.IsNullOrEmpty(doc.Id));
        });

        var store = app.Services.GetRequiredService<IVectorStore>();
        Assert.Equal(2, store.GetDocuments(sessionId).Count);
    }

    [Fact]
    public async Task SessionBatchUpload_single_unsupported_file_marks_failed()
    {
        var response = await app.Client.PostAsync(
            "/api/sessions/only-bad/documents",
            FormFilesContent(("clip.mp4", "fake video bytes")));

        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<BatchUploadResponse>();
        var bad = Assert.Single(payload!.Documents);
        Assert.Equal("failed", bad.Status);
        Assert.Contains("Only .txt, .md, .pdf and .docx", bad.Error ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task SessionBatchUpload_reports_per_file_errors_without_failing_siblings()
    {
        const string sessionId = "batch-mixed-session";
        var response = await app.Client.PostAsync(
            $"/api/sessions/{sessionId}/documents",
            FormFilesContent(("good.txt", "valid content"), ("clip.mp4", "fake video bytes")));

        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<BatchUploadResponse>();
        Assert.NotNull(payload);
        Assert.Equal(2, payload.Documents.Count);

        var good = Assert.Single(payload.Documents, doc => doc.Name == "good.txt");
        Assert.Equal("ready", good.Status);
        Assert.True(good.Chunks > 0);

        var bad = Assert.Single(payload.Documents, doc => doc.Name == "clip.mp4");
        Assert.Equal("failed", bad.Status);
        Assert.Contains("Only .txt, .md, .pdf and .docx", bad.Error ?? "", StringComparison.Ordinal);
    }

    sealed record SessionDocumentListItem(
        string Id,
        string Name,
        int Chunks,
        string Status,
        string? Error);

    [Fact]
    public async Task SessionDocumentsList_returns_ready_and_failed_rows_after_batch_upload()
    {
        const string sessionId = "list-api-session";
        await app.Client.PostAsync(
            $"/api/sessions/{sessionId}/documents",
            FormFilesContent(("ready.txt", "ready content"), ("clip.mp4", "bad")));

        var list = await app.Client.GetFromJsonAsync<List<SessionDocumentListItem>>(
            $"/api/sessions/{sessionId}/documents");
        Assert.NotNull(list);
        Assert.Equal(2, list.Count);

        var ready = Assert.Single(list, row => row.Name == "ready.txt");
        Assert.Equal("ready", ready.Status);
        Assert.True(ready.Chunks > 0);
        Assert.Null(ready.Error);

        var failed = Assert.Single(list, row => row.Name == "clip.mp4");
        Assert.Equal("failed", failed.Status);
        Assert.Equal(0, failed.Chunks);
        Assert.Contains("Only .txt, .md, .pdf and .docx", failed.Error ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task SessionDocumentsList_returns_empty_for_unknown_session()
    {
        var list = await app.Client.GetFromJsonAsync<List<SessionDocumentListItem>>(
            "/api/sessions/no-such-session/documents");
        Assert.NotNull(list);
        Assert.Empty(list);
    }

    [Fact]
    public async Task SessionBatchUpload_three_txt_files_all_reach_ready()
    {
        const string sessionId = "parallel-batch-session";
        var response = await app.Client.PostAsync(
            $"/api/sessions/{sessionId}/documents",
            FormFilesContent(
                ("one.txt", "paragraph one alpha"),
                ("two.md", "paragraph two beta"),
                ("three.txt", "paragraph three gamma")));

        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<BatchUploadResponse>();
        Assert.NotNull(payload);
        Assert.Equal(3, payload.Documents.Count);
        Assert.All(payload.Documents, doc => Assert.Equal("ready", doc.Status));

        var list = await app.Client.GetFromJsonAsync<List<SessionDocumentListItem>>(
            $"/api/sessions/{sessionId}/documents");
        Assert.Equal(3, list!.Count);
        Assert.All(list, row => Assert.Equal("ready", row.Status));
    }

    [Fact]
    public async Task SessionBatchUpload_empty_file_fails_without_poisoning_siblings()
    {
        const string sessionId = "batch-empty-session";
        var response = await app.Client.PostAsync(
            $"/api/sessions/{sessionId}/documents",
            FormFilesContent(("good.txt", "still good"), ("empty.txt", "")));

        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<BatchUploadResponse>();
        Assert.Equal("ready", payload!.Documents.Single(d => d.Name == "good.txt").Status);
        var empty = payload.Documents.Single(d => d.Name == "empty.txt");
        Assert.Equal("failed", empty.Status);
        Assert.Contains("empty", empty.Error ?? "", StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SessionBatchUpload_without_files_returns_400()
    {
        var response = await app.Client.PostAsync(
            "/api/sessions/empty-batch/documents",
            new MultipartFormDataContent());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var message = await response.Content.ReadAsStringAsync();
        Assert.Contains("No files", message);
    }
}
