using System.Text.Json;
using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Orchestration;
using Xunit;

namespace DocAI.UnitTests;

public sealed class ReportDocumentWorkerTests
{
    const string SessionId = "worker-session";

    static SearchMemoryVectorStore SeedStore()
    {
        var store = new SearchMemoryVectorStore();
        store.Add(SessionId, [new Chunk("d1", "alpha.txt", 0, "alpha finding text", [1f, 0f])]);
        store.Add(SessionId, [new Chunk("d2", "beta.txt", 0, "beta finding text", [0f, 1f])]);
        return store;
    }

    [Fact]
    public async Task CollectDocumentFindingsAsync_returns_one_finding_per_document_with_chunk_refs()
    {
        var embeddings = new FakeEmbeddingClient { DefaultVector = [1f, 0f] };
        var store = SeedStore();
        var worker = new ReportDocumentWorker(embeddings, store);

        var findings = await worker.CollectDocumentFindingsAsync(SessionId, ["d1", "d2"], "synthesize key facts");

        Assert.Equal(2, findings.Count);
        Assert.Contains(findings, finding => finding.DocumentId == "d1" && finding.ChunkIndex == 0);
        Assert.Contains(findings, finding => finding.DocumentId == "d2" && finding.ChunkIndex == 0);
        Assert.All(findings, finding => Assert.False(string.IsNullOrWhiteSpace(finding.Text)));
    }

    [Fact]
    public void Findings_are_json_serializable()
    {
        var finding = new ReportDocumentFinding("d1", "alpha.txt", 2, "excerpt");
        var json = JsonSerializer.Serialize(finding);
        var roundTrip = JsonSerializer.Deserialize<ReportDocumentFinding>(json);
        Assert.Equal(finding, roundTrip);
    }
}