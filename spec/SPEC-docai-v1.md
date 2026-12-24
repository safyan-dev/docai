# Spec: DocAI — V1

**Status:** PROPOSED (Phase 1 — Specify complete; human approval required before Plan/Implement)  
**Capability map:** `spec/capability-map.md`  
**Architecture narrative:** `docs/architecture.md`  
**Confirmed intent:** Project store `docs/intent/docai.md`

---

## Assumptions (correct before implementation)

1. **Single-user, local-first** — No multi-tenant auth in V1; one operator per deployment is acceptable.
2. **Web app** — React + Vite SPA talking to ASP.NET Core API; not mobile-native.
3. **Database** — PostgreSQL with `pgvector`; EF Core migrations applied at startup.
4. **LLM** — Google Gemini via OpenAI-compatible HTTP API (`gemini-embedding-001`, `gemini-3.5-flash-lite` or successor); tests use fakes, CI never calls live LLM.
5. **Document cap** — Up to **5** non-video documents **per chat session** (including scans/images once extractors exist).
6. **Two fixed request paths** — No LLM-authored plans, no approve-before-run gates; routing is intent classification into ask vs report pipeline.
7. **Legacy delegate/plan UI** — Superseded by this spec; archived docs describe the old direction only.

---

## Objective

DocAI is a small, credible **agentic document workspace** for learning and portfolio demos: upload documents, ask factual questions or request a short cross-document report, and always get **cited** results through a **fixed** orchestration story suitable for a five-minute interview demo.

**User:** Safyan — learning AI/product engineering for interviews and talks, not shipping a startup.

**Why V1 exists:**

- Practice real system pieces: parsing, retrieval, citations, parallel ingest, verification, synthesis.
- Own product scope: simple chat UX without “enterprise agent theater.”
- Explain clearly: parallel document ingest, **two request paths**, and why dynamic planning was skipped.

---

## User stories

| ID | Story | Module |
|---|---|---|
| US-01 | As a user, I upload up to five documents into a chat and see each file move through processing until ready or failed. | `ingest`, `sessions-ui` |
| US-02 | As a user, I reopen an earlier chat and still see its documents and messages. | `sessions-ui`, `ingest` |
| US-03 | As a user, I ask a narrow factual question and receive a streamed answer with clickable citations to source chunks. | `chat-ask`, `sessions-ui` |
| US-04 | As a user, I ask to compare or analyze across the chat’s documents and receive a structured report with citations after visible pipeline progress. | `report-pipeline`, `sessions-ui` |
| US-05 | As a user, I never approve an AI-generated “plan card”; the product picks the ask vs report path automatically. | `sessions-ui`, `chat-ask`, `report-pipeline` |
| US-06 | As an interviewer-facing demo, I can narrate: orchestrator fans out one worker per document on ingest, and report requests use verifier + writer after workers finish. | all |

---

## Workflows

### Session lifecycle

1. User lands on centered chat home (empty or session list).
2. User creates or selects a session; `sessionId` is stable across reloads.
3. Documents belong to the session; scope for ask/report defaults to all ready docs in that session (subset selection is optional V1.1 — see Open Questions).

### Ingest (`ingest`)

1. User adds files (drop zone + file picker), max 5 per session.
2. **Orchestrator** accepts the batch and spawns **one worker per document** (parallel until all complete).
3. Each worker: extract text (format-dependent) → chunk → embed → persist chunks + vectors keyed to session/document.
4. UI shows per-file status: `queued` → `processing` → `ready` | `failed` (with server error message).
5. Injection heuristics run at ingest; findings are visible when available (not silently dropped).

### Quick ask (`chat-ask`)

1. User message is classified as **quick ask** (factual/narrow scope).
2. **Path:** scoped vector retrieval → prompt with data-fenced chunks → streamed generation with citation instructions.
3. **No** verifier chain (latency and simplicity).
4. Response includes evidence mapping: numbered citations resolvable to `(docId, chunkIndex, excerpt)`.

### Report / analyze (`report-pipeline`)

1. User message is classified as **report** (analyze, compare, synthesize, multi-doc narrative).
2. **Path (fixed stages, not LLM planning):**
   - **Orchestrator** fans out **document-scoped workers** (per document or scoped set).
   - Each worker produces structured notes/findings with chunk references.
   - **Verifier** checks claims against cited sources (deterministic rules; conservative Verified / Unverified / Conflicting).
   - **Writer** produces the final markdown report or synthesis with citations.
3. UI streams stage progress (ingest-style clarity: what is running, what finished).
4. Deliverable is retained on the session for reread/export.

**Routing:** Intent classifier may be rules + light LLM label, but **must not** emit editable step plans or approval gates.

---

## Tech stack

| Layer | Choice |
|---|---|
| API | ASP.NET Core (.NET 10), minimal hosting in `backend/Program.cs` |
| Data | PostgreSQL 16+, `pgvector` (HNSW cosine), EF Core |
| Retrieval | Chunking + embeddings + scoped similarity search |
| Orchestration | Custom lightweight orchestrator (no third-party agent framework) |
| LLM | Gemini OpenAI-compatible client (`backend/Llm/`) |
| UI | React 18, Vite 5, Tailwind 4, shadcn-style components |
| Tests | xUnit, Testcontainers (integration), shared fakes (`tests/DocAI.Contracts`) |
| Eval | `evals/DocAI.Evals` offline structural gates; nightly live lane optional |

---

## Commands

**Prerequisites:** .NET 10 SDK, Node 20+, PostgreSQL with `pgvector`, Gemini API key in `backend/appsettings.json`.

```bash
# Build entire solution
dotnet build DocAI.slnx

# Unit tests
dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj

# Integration tests (Docker for Testcontainers)
dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj

# Backend API (http://localhost:5080)
cd backend && dotnet run

# Frontend dev (http://localhost:5173)
cd frontend && npm ci && npm run dev

# Frontend production build
cd frontend && npm ci && npm run build

# Offline eval gate (CI-equivalent; no live LLM)
dotnet run --project evals/DocAI.Evals -- --offline
```

---

## Project structure

```
docai/
├── spec/                    # Source of truth for V1 (this file + capability map)
├── docs/                    # Human-oriented docs (index, architecture); legacy archived
├── backend/                 # ASP.NET Core API
│   ├── Documents/           # ingest: upload, extract, chunk, embed
│   ├── Rag/                 # chat-ask: retrieval + chat SSE pipeline
│   ├── Orchestration/       # report-pipeline: workers, stages, consolidation
│   ├── Guardrails/          # injection scan, citation verify, prompt fencing
│   ├── Memory/              # session + message persistence
│   ├── Search/              # vector search abstractions
│   ├── Tools/               # read-only tool catalog for workers
│   ├── Llm/                 # provider client seam
│   └── data/                # EF entities, DbContext
├── frontend/src/            # sessions-ui
│   ├── components/          # ChatWorkspace, Composer, message cards, rail, drawer
│   └── state/               # workspace reducer + hooks
├── tests/
│   ├── DocAI.UnitTests/
│   ├── DocAI.IntegrationTests/
│   └── DocAI.Contracts/     # fakes for CI
└── evals/                   # golden set, red-team, scenario gates
```

---

## Code style

**C#:** File-scoped namespaces, `async`/`await` for I/O, interfaces for seams (`IDocumentRepository`, `IVectorSearch`, `IChatClient`). Prefer explicit types for public APIs.

```csharp
public sealed class DocumentIngestionService(
    IDocumentRepository docs,
    IEmbeddingClient embeddings,
    ILogger<DocumentIngestionService> log)
{
    public async Task<IngestResult> IngestAsync(
        Guid sessionId, IFormFile file, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(file);
        // validate → extract → chunk → embed → persist
    }
}
```

**Frontend:** Functional React components, colocated state in `useWorkspace` / reducer; CSS variables for tokens; accessibility: focus-visible, live regions for streaming.

---

## Testing strategy

| Level | Where | What |
|---|---|---|
| Unit | `tests/DocAI.UnitTests` | Chunking, prompts, verifier rules, plan-less routing, pure eval checks |
| Integration | `tests/DocAI.IntegrationTests` | HTTP endpoints, DB migrations, upload + chat SSE with fakes |
| Offline eval | `evals/DocAI.Evals --offline` | Golden citation/refusal, red-team structural, scenario checks — **no live LLM in CI** |
| Manual | Local stack | Five-minute demo script: multi-upload → cross-doc ask → short report |

**Expectations:** PRs keep `dotnet test` + `npm run build` + offline eval green. New V1 behaviors get tests at the lowest level that proves the contract (prefer integration for HTTP/SSE).

---

## Boundaries

**Always do**

- Run unit + integration tests before pushing.
- Keep citations resolvable to stored chunks.
- Use fakes in CI; no Gemini key in `ci.yml`.
- Update `spec/` when V1 scope or success criteria change.

**Ask first**

- EF schema migrations that drop data.
- New NuGet/npm dependencies.
- Changing CI workflow contracts or eval thresholds.

**Never do**

- Commit secrets or API keys.
- Reintroduce plan-approval or delegate-mode UX as product requirements.
- Remove failing tests without explicit approval.
- Call live LLM APIs from unit/integration test projects.

---

## Success criteria

1. **Demo script (manual):** Upload ≥3 documents in one session, ask one cross-doc factual question with citations, then request a short report — all without plan approval UI.
2. **Ingest parallelism:** Multiple files in one batch process concurrently; UI reflects per-file terminal state.
3. **Ask path:** Median interactive feel acceptable for demo (no verifier stage); every answer exposes ≥1 citation when content is grounded.
4. **Report path:** Pipeline runs orchestrator → workers → verifier → writer; deliverable markdown includes citations; conflicting claims labeled, not silently merged.
5. **Session persistence:** Messages and document associations survive API restart (DB-backed).
6. **CI:** `dotnet build`, both test projects, frontend build, offline eval exit 0 on PRs.

---

## Out of scope (deferred)

| Item | Why deferred |
|---|---|
| Developer/public API & webhooks | Learning project; UI is the only client |
| LLM-generated plans + user approval gates | Conflicts with V1 intent; adds UX weight |
| Multi-user auth, orgs, billing | Not interview-demo scope |
| Video/audio ingest | Intent excludes video; audio not required for V1 |
| PDF/DOCX at Reducto quality | May add pragmatic extractors later; not V1 gate |
| Sub-agent marketplace, mid-run re-planning | Enterprise theater |
| Rich exports (PDF/DOCX), cost budgets UI | Markdown + copy suffices for demo |
| Web search / external retrieval tools | Ground only in user uploads |

---

## Open questions

| ID | Question | Blocks |
|---|---|---|
| Q-01 | Exact supported file types at V1 launch: `.txt`/`.md` only, or also PDF/images with basic OCR? | `ingest` scope |
| Q-02 | Intent router: rules-only vs small LLM classifier — and fallback when ambiguous? | `chat-ask` / `report-pipeline` |
| Q-03 | Session list API shape (`GET /api/sessions`?) and cross-device sync expectations | `sessions-ui` |
| Q-04 | Retire vs repurpose existing `/api/tasks` plan endpoints from legacy delegate mode? | migration path |
| Q-05 | Per-session document subset for ask/report defaulting to “all ready” vs explicit scope chip | UX |
| Q-06 | Show injection findings inline on upload vs rail-only indicator | trust UX |

---

## Approval gate (Phase 1)

Human review requested on: module boundaries (`spec/capability-map.md`), workflows, success criteria, and open questions. **No implementation** until approved.