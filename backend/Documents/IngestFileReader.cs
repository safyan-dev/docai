using System.Text;
using Microsoft.AspNetCore.Http;

namespace DocAI.Documents;

public static class IngestFileReader
{
    public static async Task<IngestFile?> ReadAsync(IFormFile file, CancellationToken cancellationToken = default)
    {
        if (file.Length == 0) return null;

        var bytes = new MemoryStream();
        await using (var stream = file.OpenReadStream())
            await stream.CopyToAsync(bytes, cancellationToken).ConfigureAwait(false);

        if (DocumentTextExtractor.IsSupported(file.FileName))
        {
            string? text;
            try
            {
                text = DocumentTextExtractor.Extract(file.FileName, bytes.ToArray());
            }
            catch (InvalidOperationException exception)
            {
                return new IngestFile(file.FileName, "", exception.Message);
            }

            if (text is null)
                return new IngestFile(file.FileName, "", "No readable text found — the file may be scanned or corrupted.");
            return new IngestFile(file.FileName, text);
        }

        return new IngestFile(file.FileName, Encoding.UTF8.GetString(bytes.ToArray()));
    }
}
