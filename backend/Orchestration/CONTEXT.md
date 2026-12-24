# Orchestration (report pipeline)

Path B — fixed stages: fan-out document findings → verifier → writer → deliverable content.

**Owns:** `IReportPipeline`, worker/verifier/writer stages, `DeliverableBuilder`, report SSE event types.

**Must not:** Session CRUD, HTTP, or EF entities (persistence via Memory deliverable store).

**Entry points:** `IReportPipeline.RunAsync`; wired from `POST /api/sessions/{id}/report` in Api.