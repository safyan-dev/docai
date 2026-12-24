# DocAI V1 — Architecture

**Status:** Active companion to `spec/SPEC-docai-v1.md`  
**Audience:** Interview narrative + implementers aligning backend and UI

## System context

```mermaid
flowchart LR
  subgraph client["Browser (sessions-ui)"]
    UI[Chat + rail + evidence drawer]
  end
  subgraph api["ASP.NET Core API"]
    S[Sessions API]
    I[Ingest orchestrator]
    R[RAG / ask path]
    P[Report pipeline]
  end
  subgraph data["PostgreSQL + pgvector"]
    D[(documents, chunks, vectors)]
    M[(sessions, messages)]
  end
  UI --> S
  UI --> I
  UI --> R
  UI --> P
  I --> D
  R --> D
  P --> D
  S --> M
  R --> M
  P --> M
```

Single deployment: one API process, one database. No separate worker service in V1; parallelism is in-process with bounded concurrency.

## Two-path orchestration (interview story)

V1 deliberately avoids **dynamic planning** (LLM writes steps → user edits → approves). Instead, user intent selects one of two **fixed** pipelines.

### Path A — Quick ask

**When:** Narrow or factual questions (“What is the refund window in doc A?”, “Who signed first?”).

```
User message
    → intent: QUICK_ASK
    → retrieve top-k chunks (session document scope)
    → generate answer (streamed SSE)
    → citations in trace / message metadata
```

**Design choice:** No verifier stage — retrieval + citation discipline is enough; adding verifier latency hurts the “quick” path.

### Path B — Report / analyze

**When:** Compare, synthesize, audit, or multi-section report across the session corpus.

```
User message
    → intent: REPORT
    → orchestrator fans out N document workers (parallel, N ≤ session doc count)
    → each worker: read/search scoped doc → structured findings + chunk refs
    → verifier: deterministic claim ↔ source checks (Verified / Unverified / Conflicting)
    → writer: markdown report with citations
    → deliverable attached to session thread
```

**Interview talking points:**

| Topic | What to say |
|---|---|
| Why two paths? | Different latency/trust tradeoffs; not every question needs multi-agent fan-out. |
| Why fixed stages? | Predictable demos, testable contracts, no approval UX tax. |
| Why parallel ingest? | Same pattern as report workers: one coordinator, embarrassingly parallel per-document work. |
| Why verifier only on reports? | Higher stakes synthesis; ask path stays snappy. |
| What you did *not* build | LLM-authored plans, delegate mode, sub-agent marketplace. |

### Ingest parallelism (shared pattern)

Upload batch of up to 5 files:

```
POST ingest batch
    → orchestrator enqueues one job per file
    → workers: extract → chunk → embed → upsert
    → session document list updated per terminal status
```

Same **fan-out / join** mental model as report workers, but without verifier/writer — ingest joins when all files are `ready` or `failed`.

## Component placement (module map)

| Concern | Backend home |
|---|---|
| HTTP routes | `backend/Api/` (`MapDocAIApi`) |
| EF entities + migrations | `backend/Data/` |
| Upload + extract + chunk + embed | `backend/Documents/` |
| Vector search + session doc scope | `backend/Search/` |
| Quick-ask chat SSE | `backend/Rag/`, `POST /api/chat` |
| Report stages + deliverable markdown | `backend/Orchestration/` |
| Session messages + saved reports | `backend/Memory/` |
| Citation + injection | `backend/Guardrails/` |
| LLM HTTP clients | `backend/Llm/` |
| Browser UI | `frontend/src/sessions-ui/` |

Each folder has a short `CONTEXT.md` for agents; see root `AGENTS.md`.

## Data boundaries

- **Session** owns document membership and message history.
- **Chunks** are immutable per document version; re-upload replaces or versions per product decision (TBD in ingest module).
- **Embeddings** dimension must match configured model and migration schema.

## Observability (V1 minimal)

- Structured logs per ingest job and report stage.
- SSE for chat tokens and report-stage progress (reuse run-event patterns where helpful).
- No separate APM requirement for V1.