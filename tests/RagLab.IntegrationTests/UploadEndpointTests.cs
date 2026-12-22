using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using RagLab.Contracts;
using RagLab.Llm;
using RagLab.Search;
using Testcontainers.PostgreSql;

namespace RagLab.IntegrationTests;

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

public sealed class RagLabApp : IAsyncLifetime
{
    readonly PostgreSqlContainer dbContainer = new PostgreSqlBuilder("pgvector/pgvector:pg17")
        .Build();

    WebApplicationFactory<Program>? factory;

    public FakeChatClient Chat { get; } = new();
    public RecordingEmbeddingClient Embeddings { get; } = new(new FakeEmbeddingClient());
    public HttpClient Client { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        await dbContainer.StartAsync();
        factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder =>
            {
                builder.UseSetting("ConnectionStrings:Postgres", dbContainer.GetConnectionString());
                builder.UseSetting("Llm:EmbeddingDimensions", "3");
                builder.ConfigureTestServices(services =>
                {
                    services.AddSingleton<IChatClient>(Chat);
                    services.AddSingleton<IEmbeddingClient>(Embeddings);
                });
            });
        Client = factory.CreateClient();
        var health = await Client.GetAsync("/health");
        health.EnsureSuccessStatusCode();
    }

    public async Task DisposeAsync()
    {
        if (factory is not null) await factory.DisposeAsync();
        await dbContainer.DisposeAsync();
    }
}

public sealed class UploadEndpointTests(RagLabApp app) : IClassFixture<RagLabApp>
{
    sealed record UploadResult(string Id, string Name, int Chunks);

    static MultipartFormDataContent FormFileContent(string fileName, string content, string contentType = "text/plain")
    {
        var form = new MultipartFormDataContent();
        form.Add(new StringContent(content, Encoding.UTF8, contentType), "file", fileName);
        return form;
    }

    async Task<UploadResult> UploadAsync(string fileName, string content)
    {
        var response = await app.Client.PostAsync("/api/docs", FormFileContent(fileName, content));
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
        Assert.Contains("Only .txt and .md files are supported", message);

        var docs = await app.Client.GetFromJsonAsync<List<DocumentInfo>>("/api/docs");
        Assert.DoesNotContain(docs!, d => d.Name == "paper.pdf");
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
}
