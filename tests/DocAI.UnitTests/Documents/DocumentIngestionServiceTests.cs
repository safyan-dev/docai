using System.Text;
using Microsoft.AspNetCore.Http;
using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Guardrails;
using DocAI.Search;

namespace DocAI.UnitTests;

public sealed class DocumentIngestionServiceTests
{
    static DocumentIngestionService CreateService(FakeEmbeddingClient embeddings)
    {
        var store = new SearchMemoryVectorStore();
        var orchestrator = new IngestOrchestrator(store, new DocumentIngestWorker(embeddings, new TokenChunker()));
        return new DocumentIngestionService(orchestrator, new InjectionScanner());
    }

    static IFormFile FormFileOf(string fileName, string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", fileName);
    }

    [Fact]
    public async Task Ingest_rejects_blank_session_id()
    {
        var service = CreateService(new FakeEmbeddingClient());
        await Assert.ThrowsAsync<ArgumentException>(() =>
            service.IngestAsync(FormFileOf("notes.txt", "hello"), "   "));
    }

    [Fact]
    public async Task Ingest_valid_txt_chunks_embeds_and_stores()
    {
        var embeddings = new FakeEmbeddingClient();
        var service = CreateService(embeddings);
        var text = "alpha paragraph about retrieval\n\nbeta paragraph about embeddings\n\ngamma paragraph about chunking";

        var result = await service.IngestAsync(FormFileOf("notes.txt", text), DocumentSessionKeys.UnscopedUpload);

        Assert.Null(result.Error);
        Assert.Equal("notes.txt", result.Name);
        Assert.Equal(1, result.ChunkCount);
        Assert.False(string.IsNullOrEmpty(result.Id));
        Assert.Equal(1, embeddings.EmbedCallCount);
    }

    [Fact]
    public async Task IngestBatch_mixed_success_and_failure_returns_per_file_results()
    {
        var service = CreateService(new FakeEmbeddingClient());
        var files = new IFormFile[]
        {
            FormFileOf("good.txt", "hello world"),
            FormFileOf("clip.mp4", "bytes"),
        };

        var results = await service.IngestBatchAsync("batch-session", files);

        Assert.Equal(2, results.Count);
        Assert.Null(results[0].Error);
        Assert.NotNull(results[1].Error);
        Assert.Contains("Only .txt, .md, .pdf and .docx", results[1].Error);
    }

    [Fact]
    public async Task Ingest_sixth_document_in_session_returns_cap_error()
    {
        var service = CreateService(new FakeEmbeddingClient());
        const string sessionId = "svc-cap-session";
        for (var i = 0; i < SessionDocumentLimits.MaxDocumentsPerSession; i++)
        {
            var ok = await service.IngestAsync(FormFileOf($"file{i}.txt", $"paragraph {i}"), sessionId);
            Assert.Null(ok.Error);
        }

        var capped = await service.IngestAsync(FormFileOf("file5.txt", "one too many"), sessionId);

        Assert.Equal(SessionDocumentCapExceededException.ErrorMessage, capped.Error);
        Assert.Equal("", capped.Id);
    }

    [Fact]
    public async Task Ingest_unsupported_extension_returns_error_without_storing()
    {
        var service = CreateService(new FakeEmbeddingClient());

        var result = await service.IngestAsync(FormFileOf("clip.mp4", "bytes"), DocumentSessionKeys.UnscopedUpload);

        Assert.Equal("Only .txt, .md, .pdf and .docx files are supported", result.Error);
        Assert.False(string.IsNullOrEmpty(result.Id));
    }

    [Fact]
    public async Task Ingest_empty_file_returns_error()
    {
        var service = CreateService(new FakeEmbeddingClient());

        var result = await service.IngestAsync(FormFileOf("empty.txt", ""), DocumentSessionKeys.UnscopedUpload);

        Assert.Equal("File is empty", result.Error);
    }

    [Fact]
    public async Task Ingest_batches_embeddings_in_groups_of_at_most_20()
    {
        var embeddings = new FakeEmbeddingClient();
        var service = CreateService(embeddings);
        var text = string.Join("\n\n", Enumerable.Range(1, 260).Select(i => $"paragraph {i} " + new string('x', 260)));
        var expectedChunks = new TokenChunker().Split(text).Count;

        var result = await service.IngestAsync(FormFileOf("bulk.txt", text), DocumentSessionKeys.UnscopedUpload);

        Assert.Null(result.Error);
        Assert.Equal(expectedChunks, result.ChunkCount);
        Assert.True(expectedChunks >= 2);
        Assert.Equal((int)Math.Ceiling(expectedChunks / 20.0), embeddings.EmbedCallCount);
    }
}
