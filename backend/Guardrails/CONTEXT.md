# Guardrails

Citation parsing/verification and prompt-injection scanning shared by ask and report paths.

**Owns:** `CitationVerifier`, `CitationParser`, `InjectionScanner`, guarded prompt wrapper.

**Must not:** HTTP or storage; call from Rag/Orchestration only.

**Entry points:** `DeliverableBuilder.Render`; ingest-time injection scan in document pipeline.