using System.IO.Compression;
using System.Text;
using DocAI.Contracts;
using DocAI.Documents;
using DocAI.Guardrails;
using DocAI.Search;
using Microsoft.AspNetCore.Http;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Fonts.Standard14Fonts;
using UglyToad.PdfPig.Geometry;
using UglyToad.PdfPig.Writer;

namespace DocAI.UnitTests;

public sealed class DocumentTextExtractorTests
{
    [Theory]
    [InlineData("notes.txt", true)]
    [InlineData("notes.md", true)]
    [InlineData("paper.PDF", true)]
    [InlineData("report.docx", true)]
    [InlineData("clip.mp4", false)]
    [InlineData("spreadsheet.xlsx", false)]
    [InlineData("no-extension", false)]
    public void IsSupported_matches_the_v1_extension_set(string fileName, bool expected) =>
        Assert.Equal(expected, DocumentTextExtractor.IsSupported(fileName));

    [Fact]
    public void Extract_txt_decodes_utf8() =>
        Assert.Equal("héllo wörld", DocumentTextExtractor.Extract("notes.txt", Encoding.UTF8.GetBytes("héllo wörld")));

    [Fact]
    public void Extract_docx_joins_paragraphs()
    {
        var text = DocumentTextExtractor.Extract("report.docx", BuildDocx(
            "<w:p><w:r><w:t>First paragraph</w:t></w:r></w:p>",
            "<w:p><w:r><w:t>Second paragraph</w:t></w:r></w:p>"));

        Assert.Equal("First paragraph\n\nSecond paragraph", text);
    }

    [Fact]
    public void Extract_docx_without_document_entry_returns_null()
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry("other.xml");
            using var writer = entry.Open();
            writer.Write("<x/>"u8.ToArray());
        }

        Assert.Null(DocumentTextExtractor.Extract("report.docx", ms.ToArray()));
    }

    [Fact]
    public void Extract_pdf_reads_page_text()
    {
        var text = DocumentTextExtractor.Extract("paper.pdf", BuildPdf(
            "BT /F1 12 Tf 20 100 Td (Hello PDF extraction) Tj ET"));

        Assert.Contains("Hello PDF extraction", text);
    }

    [Fact]
    public void Extract_pdf_inserts_space_between_kerned_words_without_space_glyphs()
    {
        var bytes = BuildKernedPdf(
            ("Hello", 50d), ("World", 95d), ("again", 130d));

        Assert.Equal("Hello World again", DocumentTextExtractor.Extract("paper.pdf", bytes));
    }

    [Fact]
    public void Extract_pdf_keeps_glued_words_when_glyphs_are_contiguous()
    {
        // "World" placed at the exact advance edge of "Hello": no word break, no space.
        var bytes = BuildKernedPdf(("Hello", 50d), ("World", 77.6d));

        Assert.Equal("HelloWorld", DocumentTextExtractor.Extract("paper.pdf", bytes));
    }

    [Fact]
    public void Extract_pdf_without_text_returns_null()
    {
        var text = DocumentTextExtractor.Extract("paper.pdf", BuildPdf(
            "0 0 200 200 re f"));

        Assert.Null(text);
    }

    [Fact]
    public void Extract_corrupt_pdf_throws_with_clear_message() =>
        Assert.Contains("PDF could not be parsed",
            Assert.Throws<InvalidOperationException>(
                () => DocumentTextExtractor.Extract("paper.pdf", "not a pdf"u8.ToArray())).Message);

    [Fact]
    public async Task Ingest_scanned_or_corrupt_pdf_fails_with_recovery_message()
    {
        var store = new SearchMemoryVectorStore();
        var orchestrator = new IngestOrchestrator(store, new DocumentIngestWorker(new FakeEmbeddingClient(), new TokenChunker()));
        var service = new DocumentIngestionService(orchestrator, new InjectionScanner());

        var result = await service.IngestAsync(
            FormFileOfBytes("paper.pdf", "%PDF-broken"u8.ToArray()), DocumentSessionKeys.UnscopedUpload);

        Assert.Contains("PDF could not be parsed", result.Error);
    }

    [Fact]
    public async Task Ingest_docx_chunks_and_stores_like_text()
    {
        var embeddings = new FakeEmbeddingClient();
        var store = new SearchMemoryVectorStore();
        var orchestrator = new IngestOrchestrator(store, new DocumentIngestWorker(embeddings, new TokenChunker()));
        var service = new DocumentIngestionService(orchestrator, new InjectionScanner());

        var result = await service.IngestAsync(
            FormFileOfBytes("report.docx", BuildDocx(
                "<w:p><w:r><w:t>alpha paragraph about retrieval</w:t></w:r></w:p>",
                "<w:p><w:r><w:t>beta paragraph about embeddings</w:t></w:r></w:p>")),
            DocumentSessionKeys.UnscopedUpload);

        Assert.Null(result.Error);
        Assert.True(result.ChunkCount >= 1);
        Assert.Equal(1, embeddings.EmbedCallCount);
    }

    static IFormFile FormFileOfBytes(string fileName, byte[] bytes) =>
        new FormFile(new MemoryStream(bytes), 0, bytes.Length, "file", fileName);

    static byte[] BuildDocx(params string[] paragraphs)
    {
        const string ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var body = string.Join("", paragraphs);
        var xml = $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:document xmlns:w="{ns}"><w:body>{body}</w:body></w:document>
            """;

        var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var entry = zip.CreateEntry("word/document.xml");
            using var writer = entry.Open();
            writer.Write(Encoding.UTF8.GetBytes(xml));
        }

        return ms.ToArray();
    }

    static byte[] BuildKernedPdf(params (string Word, double X)[] words)
    {
        var builder = new PdfDocumentBuilder();
        var font = builder.AddStandard14Font(Standard14Font.Helvetica);
        var page = builder.AddPage(PageSize.A4);
        foreach (var (word, x) in words)
            page.AddText(word, 12, new PdfPoint(x, 750), font);
        return builder.Build();
    }

    static byte[] BuildPdf(params string[] contentStreams)
    {
        const string font = "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>";
        var contents = string.Join("\n", contentStreams);
        var bodies = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 200] /Resources << /Font << /F1 5 0 R >> >> /Contents 4 0 R >>",
            $"<< /Length {Encoding.Latin1.GetByteCount(contents)} >>\nstream\n{contents}\nendstream",
            font,
        };

        var ms = new MemoryStream();
        void Write(string s) => ms.Write(Encoding.Latin1.GetBytes(s));

        Write("%PDF-1.4\n");
        var offsets = new int[bodies.Length + 1];
        for (var i = 0; i < bodies.Length; i++)
        {
            offsets[i + 1] = (int)ms.Position;
            Write($"{i + 1} 0 obj\n{bodies[i]}\nendobj\n");
        }

        var xref = (int)ms.Position;
        Write($"xref\n0 {bodies.Length + 1}\n0000000000 65535 f \n");
        for (var i = 1; i <= bodies.Length; i++)
            Write($"{offsets[i]:D10} 00000 n \n");
        Write($"trailer\n<< /Size {bodies.Length + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF");

        return ms.ToArray();
    }
}
