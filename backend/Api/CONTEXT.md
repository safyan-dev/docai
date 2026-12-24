# Api

HTTP surface for DocAI V1: route mapping only, no domain logic.

**Owns:** `MapDocAIApi` and per-area endpoint files (`LegacyDocumentEndpoints`, `SessionEndpoints`, `ReportEndpoints`, `ChatEndpoints`).

**Must not:** Implement retrieval, ingest, pipelines, or persistence — delegate to injected services from other modules.

**Entry points:** `Program.cs` → `app.MapDocAIApi()`; primary routes `/api/sessions/*`, `/api/chat`, `/api/sessions/{id}/report`, legacy `/api/docs`.