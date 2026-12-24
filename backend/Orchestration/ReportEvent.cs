using DocAI.Guardrails;

namespace DocAI.Orchestration;

public abstract record ReportEvent;

public sealed record ReportStageProgressEvent(ReportStage Stage, bool Complete, long ElapsedMs) : ReportEvent;

public sealed record ReportDoneEvent(string Markdown, string ReferencesJson, string Title) : ReportEvent;

public sealed record ReportErrorEvent(string Message) : ReportEvent;

public sealed record ReportDocumentFinding(string DocumentId, string DocumentName, int ChunkIndex, string Text);

public sealed record VerifiedReportClaim(string ClaimText, TrustLabel Trust, ReportDocumentFinding Source);