# Rag (quick ask)

Path A — rules intent gate, scoped retrieval, streamed chat SSE, conversation memory updates.

**Owns:** `IRagPipeline`, `DocumentRetriever`, intent classifier, prompt builder wiring, `RagEvent` stream types.

**Must not:** Report verifier/writer stages or plan-style dynamic steps.

**Entry points:** `POST /api/chat` (Api) → `IRagPipeline.RunAsync`; conflicts when intent is report.