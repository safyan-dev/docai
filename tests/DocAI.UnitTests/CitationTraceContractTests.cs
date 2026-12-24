using DocAI.Rag;

namespace DocAI.UnitTests;

public sealed class CitationTraceContractTests
{
    [Fact]
    public void SourceReference_exposes_doc_id_chunk_index_and_excerpt()
    {
        var source = new SourceReference("doc-9", 2, "notes.txt", 0.91, "excerpt text");

        Assert.Equal("doc-9", source.DocId);
        Assert.Equal(2, source.ChunkIndex);
        Assert.Equal("notes.txt", source.Doc);
        Assert.Equal("excerpt text", source.Excerpt);
    }
}