using Microsoft.AspNetCore.Http;

namespace DocAI.Documents;

public static class IngestFileReader
{
    public static async Task<IngestFile?> ReadAsync(IFormFile file, CancellationToken cancellationToken = default)
    {
        if (file.Length == 0) return null;

        string text;
        await using (var stream = file.OpenReadStream())
        using (var reader = new StreamReader(stream))
            text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        return new IngestFile(file.FileName, text);
    }
}