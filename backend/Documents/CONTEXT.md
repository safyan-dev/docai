# Documents (ingest)

Parallel per-file ingest: extract → chunk → embed → persist with session-scoped status lifecycle.

**Owns:** `IngestOrchestrator`, workers, chunking, `IDocumentIngestionService`, ingest state machine.

**Must not:** Chat/report orchestration or HTTP mapping (Api module calls services here).

**Entry points:** `IDocumentIngestionService.IngestAsync` / `IngestBatchAsync`; batch API via session document POST in Api.