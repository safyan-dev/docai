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

        var ingestFile = await IngestFileReader.ReadAsync(file, CancellationToken.None).ConfigureAwait(false);
        if (ingestFile is null)
            return new IngestionResult("File is empty");

        return (await IngestBatchAsync(sessionId, [file], CancellationToken.None).ConfigureAwait(false))[0];
    }

    public async Task<IReadOnlyList<IngestionResult>> IngestBatchAsync(
        string sessionId,
        IReadOnlyList<IFormFile> files,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sessionId);
        ArgumentNullException.ThrowIfNull(files);
        if (files.Count == 0) return [];

        var ingestFiles = new List<IngestFile>(files.Count);
        var emptyIndices = new List<int>();
        for (var i = 0; i < files.Count; i++)
        {
            var parsed = await IngestFileReader.ReadAsync(files[i], cancellationToken).ConfigureAwait(false);
            if (parsed is null)
            {
                emptyIndices.Add(i);
                continue;
            }

            ingestFiles.Add(parsed);
        }

        var orchestrated = ingestFiles.Count == 0
            ? []
            : await orchestrator.IngestBatchAsync(sessionId, ingestFiles, cancellationToken).ConfigureAwait(false);

        var results = new List<IngestionResult>(files.Count);
        var ingestIndex = 0;
        for (var i = 0; i < files.Count; i++)
        {
            if (emptyIndices.Contains(i))
            {
                results.Add(new IngestionResult("File is empty", "", files[i].FileName));
                continue;
            }

            var outcome = orchestrated[ingestIndex++];
            if (outcome.Error is not null)
            {
                results.Add(outcome);
                continue;
            }

            var findings = injectionScanner.Scan(ingestFiles[ingestIndex - 1].Text);
            results.Add(outcome with { InjectionFindings = findings });
        }

        return results;
    }
}