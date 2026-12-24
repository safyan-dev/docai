using DocAI.Guardrails;
using DocAI.Search;

namespace DocAI.Documents;

public sealed class DocumentIngestionService(
    IngestOrchestrator orchestrator,
    InjectionScanner injectionScanner) : IDocumentIngestionService
{
    public async Task<IngestionResult> IngestAsync(IFormFile file, string sessionId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);

        if (file.Length == 0)
            return new IngestionResult("File is empty");

        string text;
        using (var reader = new StreamReader(file.OpenReadStream()))
            text = await reader.ReadToEndAsync().ConfigureAwait(false);

        var batch = await orchestrator.IngestBatchAsync(
            sessionId,
            [new IngestFile(file.FileName, text)],
            CancellationToken.None).ConfigureAwait(false);

        var result = batch[0];
        if (result.Error is not null)
            return result;

        var findings = injectionScanner.Scan(text);
        return result with { InjectionFindings = findings };
    }
}