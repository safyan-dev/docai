using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace DocAI.Documents;

/// <summary>
/// Q-01 pragmatic text extraction: plain decode for .txt/.md, PdfPig for .pdf,
/// OOXML document.xml for .docx. No image OCR in V1.
/// </summary>
public static class DocumentTextExtractor
{
    static readonly string[] SupportedExtensions = [".txt", ".md", ".pdf", ".docx"];

    public static bool IsSupported(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return SupportedExtensions.Any(e => string.Equals(e, extension, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Extracted text, or null when nothing readable was found.</summary>
    public static string? Extract(string fileName, byte[] bytes)
    {
        var extension = Path.GetExtension(fileName);
        return extension.ToLowerInvariant() switch
        {
            ".txt" or ".md" => Encoding.UTF8.GetString(bytes),
            ".pdf" => ExtractPdf(bytes),
            ".docx" => ExtractDocx(bytes),
            _ => null,
        };
    }

    static string? ExtractPdf(byte[] bytes)
    {
        try
        {
            using var source = new MemoryStream(bytes);
            using var document = PdfDocument.Open(source);
            var pages = new List<string>();
            foreach (var page in document.GetPages())
            {
                // Reconstruct words from glyph positions: many PDFs kern words without
                // space glyphs, which the naive page.Text renders as glued words.
                var text = RenderLetters(page.Letters);
                pages.Add(text.Length > 0 ? text : page.Text);
            }

            var joined = string.Join(
                "\n\n",
                pages.Where(pageText => !string.IsNullOrWhiteSpace(pageText)));
            return joined.Length == 0 ? null : joined;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("PDF could not be parsed — the file may be corrupted.", exception);
        }
    }

    /// <summary>
    /// Rebuilds text from letters: lines clustered by Y; a space is inserted when a
    /// glyph starts past the previous glyph's advance width by more than a small
    /// tolerance. Ink-box side bearings inside words stay under the tolerance, while
    /// a rendered word break (even one kerned without a space glyph) exceeds it.
    /// </summary>
    static string RenderLetters(IReadOnlyList<Letter> letters)
    {
        if (letters.Count == 0) return string.Empty;

        var lines = new List<List<Letter>>();
        foreach (var letter in letters.OrderByDescending(l => l.BoundingBox.Bottom))
        {
            var height = Math.Min(letter.BoundingBox.Height, 12.0);
            var line = lines.FirstOrDefault(g =>
                Math.Abs(g[0].BoundingBox.Bottom - letter.BoundingBox.Bottom) <= height * 0.6);
            if (line is null)
                lines.Add([letter]);
            else
                line.Add(letter);
        }

        var builder = new StringBuilder();
        foreach (var line in lines)
        {
            if (builder.Length > 0) builder.Append('\n');
            Letter? previous = null;
            foreach (var letter in line.OrderBy(l => l.BoundingBox.Left))
            {
                if (previous is not null)
                {
                    var pastAdvance = letter.BoundingBox.Left - (previous.BoundingBox.Left + previous.Width);
                    var threshold = Math.Max(0.8, 0.07 * previous.PointSize);
                    if (pastAdvance >= threshold && !IsSpace(previous.Value))
                        builder.Append(' ');
                }

                if (!IsSpace(letter.Value) || (builder.Length > 0 && builder[^1] != ' '))
                    builder.Append(letter.Value);
                previous = letter;
            }
        }

        return builder.ToString();
    }

    static bool IsSpace(string value) => string.IsNullOrEmpty(value) || value.All(char.IsWhiteSpace);

    static string? ExtractDocx(byte[] bytes)
    {
        try
        {
            using var source = new MemoryStream(bytes);
            using var zip = new ZipArchive(source, ZipArchiveMode.Read);
            var entry = zip.GetEntry("word/document.xml");
            if (entry is null) return null;

            using var stream = entry.Open();
            using var reader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var document = XDocument.Load(reader);

            const string ns = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
            var text = string.Join(
                "\n\n",
                document.Descendants(XName.Get("p", ns))
                    .Select(paragraph => string.Concat(paragraph.Descendants(XName.Get("t", ns)).Select(t => t.Value)))
                    .Where(paragraphText => !string.IsNullOrWhiteSpace(paragraphText)));
            return text.Length == 0 ? null : text;
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException("DOCX could not be parsed — the file may be corrupted.", exception);
        }
    }
}
