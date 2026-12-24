# DocAI V1 — Implementation tasks

Ordered checklist. Details and phases: `tasks/plan.md`.

---

## Task 1: Session–document schema and ingest status fields

**Description:** Add EF schema so documents belong to a chat session and carry ingest lifecycle status (`queued`, `processing`, `ready`, `failed`) plus optional error text.

**Acceptance criteria:**

- [ ] `documents` (or equivalent) includes `session_id`, `status`, `error_message`, timestamps
- [ ] Migration applies cleanly via startup initializer
- [ ] Snapshot updated

**Verification:**

- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj --filter MigrationTests`
- [ ] `dotnet build DocAI.slnx`

**Dependencies:** None

**Files likely touched:**

- `backend/data/DocumentEntity.cs`
- `backend/data/RagDbContext.cs`
- `backend/Migrations/*`
- `tests/DocAI.IntegrationTests/MigrationTests.cs`

**Estimated scope:** Medium (3–5 files)

---

## Task 2: Session-scoped document store and five-doc cap

**Description:** Extend vector/document persistence so queries are session-scoped and enforce max five non-terminal documents per session.

**Acceptance criteria:**

- [ ] `IDocumentRepository` / `IVectorStore` support list-by-session and cap enforcement
- [ ] Attempting a sixth upload returns 400 with stable error body
- [ ] Unit tests cover cap and session filter

**Verification:**

- [ ] `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj --filter Document`
- [ ] `dotnet build DocAI.slnx`

**Dependencies:** Task 1

**Files likely touched:**

- `backend/Search/IDocumentRepository.cs`
- `backend/Search/EfVectorStore.cs`
- `backend/Search/DocumentInfo.cs`
- `tests/DocAI.UnitTests/*`

**Estimated scope:** Medium (3–5 files)

---

## Task 3: Parallel per-document ingest orchestrator

**Description:** Replace synchronous single-file ingest with an orchestrator that fans out one worker per file (bounded concurrency), updating per-document status through the lifecycle.

**Acceptance criteria:**

- [ ] Batch accept enqueues N jobs; workers run extract → chunk → embed → persist
- [ ] Status transitions observable as `queued` → `processing` → `ready`|`failed`
- [ ] Failure in one file does not block others in the batch

**Verification:**

- [ ] `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj --filter Ingest`
- [ ] Manual: upload 3 files; logs show overlapping processing

**Dependencies:** Task 2

**Files likely touched:**

- `backend/Documents/DocumentIngestionService.cs`
- `backend/Documents/IngestOrchestrator.cs` (new)
- `backend/DependencyInjection/ServiceCollectionExtensions.cs`
- `tests/DocAI.UnitTests/DocumentIngestionServiceTests.cs`

**Estimated scope:** Medium (4–5 files)

---

## Task 4: Session batch upload HTTP API

**Description:** Expose HTTP API to upload one or more files into a session (multipart), returning per-file ids and initial status.

**Acceptance criteria:**

- [ ] `POST /api/sessions/{sessionId}/documents` accepts multiple files
- [ ] Allowed types per Q-01: text/markdown, PDF, DOCX, PPT/PPTX, XLS/XLSX, and similar office/document formats (no video); reject others with stable 400/`failed`
- [ ] Unknown session returns 404 or auto-creates per sessions API decision (document in response)
- [ ] Injection findings included in response payload when present

**Verification:**

- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj --filter Upload`
- [ ] `dotnet build DocAI.slnx`

**Dependencies:** Task 3

**Files likely touched:**

- `backend/Program.cs`
- `backend/Documents/IDocumentIngestionService.cs`
- `tests/DocAI.IntegrationTests/UploadEndpointTests.cs`

**Estimated scope:** Small–Medium (3–4 files)

---

## Task 5: Session documents list API

**Description:** Add read API for session document list with status, error, chunk counts, and injection findings for UI polling.

**Acceptance criteria:**

- [ ] `GET /api/sessions/{sessionId}/documents` returns ordered list with terminal states
- [ ] Ready docs include id, name, chunk count; failed include server error message

**Verification:**

- [ ] Integration test: upload → poll until all terminal
- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj`

**Dependencies:** Task 4

**Files likely touched:**

- `backend/Program.cs`
- `backend/Search/DocumentInfo.cs`
- `tests/DocAI.IntegrationTests/UploadEndpointTests.cs`

**Estimated scope:** Small (2–3 files)

---

## Task 6: Ingest integration tests (parallel batch + failure)

**Description:** Add integration coverage for concurrent ingest, allowed office formats (at least one of docx/pptx/xlsx or pdf), and explicit failure path (empty/unsupported/video).

**Acceptance criteria:**

- [ ] Test asserts multiple docs reach `ready` in one session
- [ ] Test covers at least one Q-01 office format and plain text or markdown
- [ ] Test asserts disallowed type (e.g. video) or unreadable file yields `failed` without poisoning siblings

**Verification:**

- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj --filter Upload`
- [ ] Full integration project green

**Dependencies:** Task 5

**Files likely touched:**

- `tests/DocAI.IntegrationTests/UploadEndpointTests.cs`
- `tests/DocAI.Contracts/*` (if new fixtures)

**Estimated scope:** Small (1–2 files)

---

## Checkpoint: After Tasks 1–6

- [ ] Integration ingest tests pass
- [ ] Manual multi-file upload shows parallel terminal states

---

## Task 7: Rules-first intent classifier

**Description:** Implement `IIntentClassifier` distinguishing `QuickAsk` vs `Report` using deterministic rules; ambiguous → quick ask.

**Acceptance criteria:**

- [ ] Unit tests cover report phrases, ask phrases, and ambiguous default
- [ ] No plan/step output types in classifier API

**Verification:**

- [ ] `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj --filter Intent`
- [ ] `dotnet build DocAI.slnx`

**Dependencies:** Task 2

**Files likely touched:**

- `backend/Rag/IIntentClassifier.cs` (new)
- `backend/Rag/RulesIntentClassifier.cs` (new)
- `tests/DocAI.UnitTests/*`

**Estimated scope:** Small–Medium (3 files)

---

## Task 8: Session-scoped retrieval for chat

**Description:** Ensure retriever only searches chunks belonging to ready documents in the request session (default all ready docs).

**Acceptance criteria:**

- [ ] Retrieval with session id excludes other sessions’ chunks
- [ ] Empty ready set returns graceful SSE error or empty-sources trace

**Verification:**

- [ ] `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj --filter Retriev`
- [ ] Integration chat test with scoped docs

**Dependencies:** Task 2, Task 7

**Files likely touched:**

- `backend/Rag/DocumentRetriever.cs`
- `backend/Rag/IRetriever.cs`
- `tests/DocAI.UnitTests/*`

**Estimated scope:** Small (2–3 files)

---

## Task 9: Chat ask path wiring

**Description:** Route classified quick-ask messages through existing RAG SSE pipeline only; report intents do not enter this endpoint.

**Acceptance criteria:**

- [ ] `POST /api/chat` handles quick ask (or split endpoint documented in Program.cs)
- [ ] Report intent returns 409 or routes client to report endpoint without running RAG quick path
- [ ] Session memory updated after stream completes (existing compactor)

**Verification:**

- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj --filter Chat`
- [ ] Manual SSE stream shows tokens + trace event

**Dependencies:** Task 7, Task 8

**Files likely touched:**

- `backend/Program.cs`
- `backend/Rag/RagPipeline.cs`
- `tests/DocAI.IntegrationTests/*`

**Estimated scope:** Medium (3–4 files)

---

## Task 10: Citation trace contract

**Description:** Enrich SSE trace/sources so UI can resolve `(docId, chunkIndex, excerpt)` for clickable citations.

**Acceptance criteria:**

- [ ] `TraceEvent` / source references include stable doc id and chunk index
- [ ] Contract documented in RagEvent types; integration test asserts fields present

**Verification:**

- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj`
- [ ] `dotnet build DocAI.slnx`

**Dependencies:** Task 9

**Files likely touched:**

- `backend/Rag/RagEvent.cs`
- `backend/Rag/RagPipeline.cs`
- `tests/DocAI.IntegrationTests/*`

**Estimated scope:** Small (2–3 files)

---

## Checkpoint: After Tasks 7–10

- [ ] Quick ask E2E via API with citations in trace
- [ ] No verifier invocation on ask path

---

## Task 11: Fixed ReportPipeline stage model

**Description:** Introduce `ReportPipeline` with fixed stages (orchestrate → workers → verifier → writer); no `IPlanner` or user-editable steps.

**Acceptance criteria:**

- [ ] Public API surface exposes stage enum and progress callbacks
- [ ] Unit test runs pipeline with fake chat/embeddings

**Verification:**

- [ ] `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj --filter Report`
- [ ] `dotnet build DocAI.slnx`

**Dependencies:** Task 2, Task 7

**Files likely touched:**

- `backend/Orchestration/ReportPipeline.cs` (new)
- `backend/Orchestration/IReportPipeline.cs` (new)
- `backend/DependencyInjection/ServiceCollectionExtensions.cs`

**Estimated scope:** Medium (3–4 files)

---

## Task 12: Document worker stage

**Description:** Fan out one worker per ready session document; each emits structured findings with chunk references (reuse tool layer).

**Acceptance criteria:**

- [ ] Workers run with bounded parallelism ≤ session doc count
- [ ] Output schema is JSON-serializable and stable for verifier input
- [ ] Unit test with two fake docs

**Verification:**

- [ ] `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj`
- [ ] `dotnet build DocAI.slnx`

**Dependencies:** Task 11

**Files likely touched:**

- `backend/Orchestration/ReportDocumentWorker.cs` (new)
- `backend/Tools/SearchDocsTool.cs`
- `backend/Tools/ReadDocChunkTool.cs`

**Estimated scope:** Medium (4–5 files)

---

## Task 13: Verifier + writer stages

**Description:** Pipe worker findings through `CitationVerifier`, then writer LLM prompt producing markdown report with citations and conflict labels.

**Acceptance criteria:**

- [ ] Conflicting claims appear labeled in output markdown
- [ ] Verifier-only rules (no extra LLM) for trust labels
- [ ] Unit tests with golden claims from `DocAI.UnitTests`

**Verification:**

- [ ] `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj --filter Citation`
- [ ] `dotnet build DocAI.slnx`

**Dependencies:** Task 12

**Files likely touched:**

- `backend/Guardrails/CitationVerifier.cs`
- `backend/Orchestration/ReportPipeline.cs`
- `tests/DocAI.UnitTests/*`

**Estimated scope:** Medium (3–4 files)

---

## Task 14: Report HTTP + SSE progress API

**Description:** Add `POST /api/sessions/{sessionId}/report` (or equivalent) streaming stage progress events analogous to chat SSE.

**Acceptance criteria:**

- [ ] Client receives stage start/complete events for worker, verifier, writer
- [ ] Final event includes deliverable id or inline markdown reference

**Verification:**

- [ ] Integration test subscribes to SSE and asserts stage order
- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj`

**Dependencies:** Task 13

**Files likely touched:**

- `backend/Program.cs`
- `backend/Monitoring/EventHub.cs` (reuse if applicable)
- `tests/DocAI.IntegrationTests/*`

**Estimated scope:** Medium (3–5 files)

---

## Task 15: Session-attached deliverable persistence

**Description:** Store report markdown deliverable linked to session (and message id), retrievable after restart.

**Acceptance criteria:**

- [ ] `GET` endpoint returns latest deliverable for a session message or report run id
- [ ] DB entity includes `session_id`; migration if needed

**Verification:**

- [ ] Integration test: run report → fetch deliverable
- [ ] API restart test optional (same DB)

**Dependencies:** Task 14

**Files likely touched:**

- `backend/data/DeliverableEntity.cs`
- `backend/Orchestration/DbDeliverableStore.cs`
- `backend/Program.cs`

**Estimated scope:** Medium (3–4 files)

---

## Task 16: Report pipeline integration tests

**Description:** End-to-end report path with fakes: upload docs → report request → deliverable with citation markers.

**Acceptance criteria:**

- [ ] No calls to `/api/tasks` or plan endpoints
- [ ] Asserts markdown contains citation pattern and stage events received

**Verification:**

- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj`
- [ ] `dotnet run --project evals/DocAI.Evals -- --offline` (may fail until Task 26 — note in PR)

**Dependencies:** Task 15

**Files likely touched:**

- `tests/DocAI.IntegrationTests/ReportPipelineTests.cs` (new)
- `tests/DocAI.Contracts/*`

**Estimated scope:** Small–Medium (2–3 files)

---

## Checkpoint: After Tasks 11–16

- [ ] Report path works without plan approval
- [ ] Deliverable persisted and readable

---

## Task 17: Sessions REST API

**Description:** Implement list/create/load session endpoints backed by `chat_sessions` / messages tables.

**Acceptance criteria:**

- [ ] `GET /api/sessions` returns id, summary, createdAt
- [ ] `POST /api/sessions` creates id
- [ ] `GET /api/sessions/{id}` returns messages + document ids

**Verification:**

- [ ] New integration tests for sessions
- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj`

**Dependencies:** Task 5, Task 9

**Files likely touched:**

- `backend/Program.cs`
- `backend/Memory/DbConversationSessionStore.cs`
- `backend/Memory/ISessionStore.cs`
- `tests/DocAI.IntegrationTests/*`

**Estimated scope:** Medium (4–5 files)

---

## Task 18: Frontend session bootstrap and list rail

**Description:** Wire `useWorkspace` to server sessions: create/select session, persist `sessionId`, populate left rail list.

**Acceptance criteria:**

- [ ] Reload keeps current session via stored id
- [ ] Left rail lists prior sessions from API

**Verification:**

- [ ] `cd frontend && npm run build`
- [ ] Manual: create two sessions; switch between them

**Dependencies:** Task 17

**Files likely touched:**

- `frontend/src/state/useWorkspace.js`
- `frontend/src/state/workspaceReducer.js`
- `frontend/src/components/LeftRail.jsx`

**Estimated scope:** Medium (3–4 files)

---

## Task 19: Upload UX — multi-file and status

**Description:** Composer/drop zone uploads up to 5 files to session endpoint; document cards show status and injection hints.

**Acceptance criteria:**

- [ ] Per-file status badges match API states
- [ ] Failed upload shows server error message
- [ ] Injection findings visible on card (per Q-06)

**Verification:**

- [ ] `cd frontend && npm run build`
- [ ] Manual: upload batch with one bad file

**Dependencies:** Task 5, Task 18

**Files likely touched:**

- `frontend/src/components/Composer.jsx`
- `frontend/src/components/DocumentMessage.jsx`
- `frontend/src/components/ChatWorkspace.jsx`

**Estimated scope:** Medium (3–4 files)

---

## Task 20: Ask streaming UI + citations

**Description:** Render chat SSE tokens; trace/sources open evidence drawer with chunk excerpts; no plan/delegate affordances.

**Acceptance criteria:**

- [ ] Clicking citation focuses source excerpt
- [ ] Live region announces streaming for a11y
- [ ] Quick ask does not show pipeline stage chrome

**Verification:**

- [ ] `cd frontend && npm run build`
- [ ] Manual cross-doc factual question with citations

**Dependencies:** Task 10, Task 19

**Files likely touched:**

- `frontend/src/components/ChatWorkspace.jsx`
- `frontend/src/state/useWorkspace.js`
- `frontend/src/styles.css`

**Estimated scope:** Medium (3–5 files)

---

## Task 21: Report progress UI + deliverable

**Description:** When user sends report-classified message, show stage progress and render deliverable card (markdown + citations).

**Acceptance criteria:**

- [ ] Stage labels match backend events
- [ ] Deliverable retained in thread for reread
- [ ] Uses `DeliverableCard.jsx` or successor

**Verification:**

- [ ] `cd frontend && npm run build`
- [ ] Manual: request short cross-doc report

**Dependencies:** Task 14, Task 20

**Files likely touched:**

- `frontend/src/components/DeliverableCard.jsx`
- `frontend/src/components/ChatWorkspace.jsx`
- `frontend/src/state/useWorkspace.js`

**Estimated scope:** Medium (3–4 files)

---

## Task 22: Chat home empty state

**Description:** Centered home when no messages: clear upload → ready → ask CTA; remove delegate starter prompts.

**Acceptance criteria:**

- [ ] No “Delegate a task” or plan starter chips
- [ ] README/demo script steps align with SPEC success criteria 1

**Verification:**

- [ ] `cd frontend && npm run build`
- [ ] Manual five-minute demo script once

**Dependencies:** Task 19, Task 21

**Files likely touched:**

- `frontend/src/components/ChatWorkspace.jsx`
- `frontend/src/App.jsx`
- `README.md` (if demo steps outdated)

**Estimated scope:** Small (2–3 files)

---

## Checkpoint: After Tasks 17–22

- [ ] Full demo script without plan UI
- [ ] Frontend build clean

---

## Task 23: Remove plan/delegate UI and state

**Description:** Delete all delegate/plan-approve UI and client state: plan cards, run-monitor cards tied to approval runs, delegate reducer slice, composer delegate gate, legacy hash redirects, and any `/api/tasks` / `/api/plans` client usage.

**Acceptance criteria:**

- [ ] Delete `PlanCard.jsx` and remove plan message types from render tree
- [ ] Remove or repurpose `RunProgressCard.jsx` / run-monitor UI that only served approval-gated runs (delete if unused by V1 report progress)
- [ ] No `delegate` slice or plan-card actions in `workspaceReducer.js` / `useWorkspace.js`
- [ ] No fetch to `/api/tasks`, `/api/plans/*`, or approval-gated `/api/runs` from `frontend/src`
- [ ] No “Delegate a task” / plan starter strings in UI
- [ ] Frontend build green

**Verification:**

- [ ] `cd frontend && npm run build`
- [ ] `rg -i 'api/tasks|api/plans|delegate|PlanCard|approve.*plan' frontend/src` — zero hits in product code

**Dependencies:** Task 21

**Files likely touched:**

- `frontend/src/state/workspaceReducer.js`
- `frontend/src/state/useWorkspace.js`
- `frontend/src/components/PlanCard.jsx` (delete)
- `frontend/src/components/RunProgressCard.jsx` (delete or V1-only)
- `frontend/src/components/Composer.jsx`
- `frontend/src/components/ChatWorkspace.jsx`
- `frontend/src/components/agentLabels.js` (delete if delegate-only)

**Estimated scope:** Medium (4–5 files)

---

## Task 24: Remove plan/task HTTP endpoints

**Description:** Unmap legacy delegate HTTP surface: `/api/tasks`, all `/api/plans/*`, and run endpoints that only exist for approval-gated plan runs (`POST /api/plans/{id}/runs`, run list/cancel/deliverable tied to obsolete run ids if superseded by session report API). **No stub routes or compatibility redirects.**

**Acceptance criteria:**

- [ ] No mapped routes for `/api/tasks`, `/api/plans`, or approval-gated run creation in `Program.cs`
- [ ] V1 endpoints (`/api/chat`, session ingest, report SSE, session deliverables) unchanged and covered by tests
- [ ] OpenAPI/Swagger or README do not document removed routes

**Verification:**

- [ ] `dotnet build DocAI.slnx`
- [ ] `rg '/api/tasks|/api/plans' backend/Program.cs` — zero matches

**Dependencies:** Task 16, Task 23

**Files likely touched:**

- `backend/Program.cs`
- `backend/DependencyInjection/ServiceCollectionExtensions.cs`

**Estimated scope:** Small–Medium (2–3 files)

---

## Task 25: Delete legacy planner/plan-store modules

**Description:** Remove planner approval stack and persistence: `Planner`, `PlanStateMachine`, `PlanSchema`, `IPlanStore`, `DbPlanStore`, `PlanEntity`, plan-related migrations or follow-up migration dropping `plans` tables if unused. **Delete source files; do not leave unused types for “later.”**

**Acceptance criteria:**

- [ ] No `IPlanner` / `IPlanStore` registration in DI
- [ ] Plan entity removed from `RagDbContext` (with migration) or table unused and dropped
- [ ] Solution builds with zero references to `PlanStatus`, `PlanDocument`, `PlanStateMachine` outside git history

**Verification:**

- [ ] `dotnet build DocAI.slnx`
- [ ] `rg 'PlanStateMachine|IPlanStore|class Planner' backend` — zero hits

**Dependencies:** Task 24

**Files likely touched:**

- `backend/Orchestration/Planner.cs` (delete)
- `backend/Orchestration/PlanStateMachine.cs` (delete)
- `backend/Orchestration/PlanSchema.cs` (delete)
- `backend/Orchestration/DbPlanStore.cs` (delete)
- `backend/data/PlanEntity.cs` (delete)
- `backend/data/RagDbContext.cs`
- `backend/Migrations/*`

**Estimated scope:** Medium (5–8 files — split migration if needed)

---

## Task 26: Remove legacy RunWorker / step-runner stack

**Description:** Delete approval-run execution path (`RunWorker`, `StepRunner`, `RealStepExecutor`, plan-driven `RunQueue` wiring) when `ReportPipeline` owns long-running work. Remove run stores/entities only used by delegate mode, or narrow to what session report deliverables need.

**Acceptance criteria:**

- [ ] No background service starts plan-scoped runs from removed APIs
- [ ] `ReportPipeline` is the sole multi-stage orchestration entry for cross-doc reports
- [ ] Delete unused files rather than leaving deprecated classes
- [ ] Unit tests for deleted types removed or rewritten against `ReportPipeline`

**Verification:**

- [ ] `dotnet build DocAI.slnx`
- [ ] `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj`
- [ ] `rg 'RunWorker|StepRunner|POST /api/tasks' backend tests` — zero hits

**Dependencies:** Task 25, Task 16

**Files likely touched:**

- `backend/Orchestration/RunWorker.cs`
- `backend/Orchestration/StepRunner.cs`
- `backend/Orchestration/RealStepExecutor.cs`
- `backend/Orchestration/RunQueue.cs`
- `backend/DependencyInjection/ServiceCollectionExtensions.cs`
- `tests/DocAI.UnitTests/RunLifecycleTests.cs` (delete or rewrite)

**Estimated scope:** Large — split across commits; ≤5 files per slice

---

## Task 27: Rewrite evals and integration tests (V1-only)

**Description:** Replace `ScenarioRunner` delegate flow with ingest → quick ask → report. **Delete** integration tests that only validate plan approval (`ParallelRunTests`, `SequentialRunTests`, `RetryRunTests`, `CancelBoundaryRunTests`, `RunPersistenceTests`, `TokenRollupRunTests`, etc.) unless rewritten for V1.

**Acceptance criteria:**

- [ ] `dotnet run --project evals/DocAI.Evals -- --offline` exits 0 with V1 scenarios only
- [ ] No test or eval source references `POST /api/tasks`, `/api/plans/`, or plan approve
- [ ] CI-equivalent commands in SPEC still pass

**Verification:**

- [ ] `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj`
- [ ] `dotnet run --project evals/DocAI.Evals -- --offline`
- [ ] `rg '/api/tasks|/api/plans' tests evals` — zero hits

**Dependencies:** Task 26

**Files likely touched:**

- `evals/DocAI.Evals/ScenarioRunner.cs`
- `evals/DocAI.Evals/README.md`
- `tests/DocAI.IntegrationTests/*RunTests.cs` (delete or rewrite)
- `tests/DocAI.UnitTests/CancelBoundaryTests.cs` (delete or rewrite)

**Estimated scope:** Large — multiple PR slices

---

## Task 28: Final legacy purge gate

**Description:** Repo-wide verification that no delegate/plan-approve artifacts remain in product code. Remove straggling dead CSS, comments advertising delegate mode, and unused exports.

**Acceptance criteria:**

- [ ] `rg -i 'delegate mode|plan card|awaiting_approval|/api/tasks|PlanAgent' backend frontend evals` — no matches in non-historical docs (spec may mention as out-of-scope)
- [ ] No compatibility shims (proxy endpoints, feature flags defaulting to old behavior)
- [ ] `tasks/plan.md` open questions remain USER-CONFIRMED 2026-12-24

**Verification:**

- [ ] Full CI suite: `dotnet build DocAI.slnx`, both test projects, `cd frontend && npm run build`, offline eval
- [ ] Manual grep gate recorded in PR description or commit message

**Dependencies:** Task 27

**Files likely touched:**

- Residual files flagged by grep (open-ended)
- `frontend/src/styles.css` (plan/delegate styles)
- `README.md` / `evals/DocAI.Evals/README.md` (remove delegate instructions)

**Estimated scope:** Small–Medium (variable)

---

## Checkpoint: V1 complete

- [ ] SPEC success criteria 1–6 met
- [ ] All CI commands green
- [ ] Task 28 grep gate pass — no plan-approval or delegate product surface remains