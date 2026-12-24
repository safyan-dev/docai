# Implementation Plan: DocAI V1

**Source spec:** `spec/SPEC-docai-v1.md` (human approved 2026-12-24)  
**Capability map:** `spec/capability-map.md`  
**Intent:** `docs/intent.md`  
**Task list:** `tasks/todo.md`

## Overview

Deliver V1 as four build slices: **ingest** → **chat-ask** and **report-pipeline** (parallel after ingest) → **sessions-ui**, then **strip all legacy delegate/plan-approve code** (UI, APIs, modules, tests, evals) that does not match V1 intent. The repo already has synchronous single-file upload, a working RAG chat SSE path, citation verifier primitives, and a legacy planner/run approval stack to remove—not shim.

## Architecture decisions

- **Vertical slices within each module** — Each task ships a testable contract (schema + API + minimal UI hook where relevant) rather than “all backend then all frontend.”
- **Reuse, don’t resurrect** — Report pipeline reuses tools (`SearchDocsTool`, `ReadDocChunkTool`), `CitationVerifier`, deliverable storage, and SSE event patterns from legacy runs; it does **not** expose LLM-authored plans or approval gates.
- **Session as scope boundary** — Documents, messages, and deliverables are keyed to `sessionId`; retrieval and workers never scan global doc lists.
- **Intent routing** — Rules-first classifier (report vs quick ask); ambiguous utterances default to quick ask for demo latency.
- **Legacy retirement (hard delete)** — No compatibility shims unless the spec explicitly requires them. Remove plan/approve/delegate mode end-to-end: UI components and state, `/api/tasks` and plan-gated run flows, unused orchestration types (`Planner`, `PlanStateMachine`, plan stores/entities), run-monitor chrome tied to approval runs, and tests/evals that only exercised the old path. Keep only primitives V1 reuses (tools, `CitationVerifier`, deliverable storage, SSE patterns).
- **Allowed ingest types (Q-01)** — Plain text and markdown (`.txt`, `.md`, …), PDF, Word (`.doc`, `.docx`), PowerPoint (`.ppt`, `.pptx`), Excel (`.xls`, `.xlsx`), and similar office/document formats via `DocumentTextExtractor`; **no video** (and no standalone image OCR as a product guarantee). Unsupported or unreadable files → `failed` with a clear message.

## Dependency graph

```
ingest (session docs + parallel jobs + status API)
    │
    ├──────────────────┬─────────────────────┐
    ▼                  ▼                     │
chat-ask          report-pipeline            │
(intent+scoped    (fixed stages +            │
 RAG SSE)          verifier + writer)       │
    │                  │                     │
    └────────┬─────────┘                     │
             ▼                               │
        sessions-ui (integrate + polish)      │
             │                               │
             ▼                               │
   legacy purge (UI + APIs + modules + tests) ◄──┘
```

## Task list (index)

### Phase A — `ingest` (Tasks 1–6)

- [ ] Task 1: Session–document schema and ingest status fields
- [ ] Task 2: Session-scoped document store and five-doc cap
- [ ] Task 3: Parallel per-document ingest orchestrator
- [ ] Task 4: Session batch upload HTTP API
- [ ] Task 5: Session documents list API (status + injection findings)
- [ ] Task 6: Ingest integration tests (parallel batch + failure path)

### Checkpoint: Ingest

- [ ] `dotnet test tests/DocAI.IntegrationTests` — upload/session tests green
- [ ] Manual: upload 3 files to one session; observe concurrent processing and per-file terminal states

### Phase B — `chat-ask` (Tasks 7–10) · parallel with Phase C after Task 2

- [ ] Task 7: Rules-first intent classifier
- [ ] Task 8: Session-scoped retrieval for chat
- [ ] Task 9: Chat ask path wiring (classifier → RAG SSE only)
- [ ] Task 10: Citation trace contract (docId, chunkIndex, excerpt)

### Checkpoint: Ask path

- [ ] Unit + integration: quick ask returns streamed answer with ≥1 resolvable citation
- [ ] No verifier stage on ask path (latency check in manual demo)

### Phase C — `report-pipeline` (Tasks 11–16) · parallel with Phase B after Task 2

- [ ] Task 11: Fixed `ReportPipeline` stage model (no planner)
- [ ] Task 12: Document worker stage (structured findings + chunk refs)
- [ ] Task 13: Verifier + writer stages
- [ ] Task 14: Report HTTP + SSE progress API
- [ ] Task 15: Session-attached deliverable persistence
- [ ] Task 16: Report pipeline integration tests (fakes only)

### Checkpoint: Both request paths

- [ ] Offline eval structural gate still passes or scenarios updated in Task 26
- [ ] Manual: one quick ask + one cross-doc report in same session without plan UI

### Phase D — `sessions-ui` (Tasks 17–22)

- [ ] Task 17: Sessions REST API (list, create, load thread)
- [ ] Task 18: Frontend session bootstrap and list rail
- [ ] Task 19: Upload UX — multi-file, per-file status, injection hint
- [ ] Task 20: Ask streaming UI + clickable citations / evidence drawer
- [ ] Task 21: Report progress UI + deliverable reread
- [ ] Task 22: Chat home empty state and demo script alignment

### Checkpoint: End-to-end demo

- [ ] Success criteria 1–5 from SPEC (demo script, parallelism, ask, report, persistence)
- [ ] `cd frontend && npm run build` clean

### Phase E — Legacy retirement (Tasks 23–28)

- [ ] Task 23: Remove plan/delegate UI, run-monitor chrome, and client state
- [ ] Task 24: Remove `/api/tasks`, `/api/plans/*`, and approval-gated run HTTP surface
- [ ] Task 25: Delete legacy planner/plan-store modules and EF plan artifacts
- [ ] Task 26: Remove or repurpose legacy `RunWorker` / step-runner stack not used by `ReportPipeline`
- [ ] Task 27: Rewrite evals and integration tests for V1-only flows (delete plan-gated tests)
- [ ] Task 28: Final legacy purge gate (repo grep + delete dead files; no shims)

### Checkpoint: Complete

- [ ] CI: `dotnet build DocAI.slnx`, both test projects, frontend build, `dotnet run --project evals/DocAI.Evals -- --offline`
- [ ] Zero product references to plan approval, delegate mode, or `/api/tasks` (see Task 28 grep gate)

## Parallelization

| Work | Parallel? | Notes |
|------|-------------|--------|
| Tasks 7–10 vs 11–16 | **Yes** (after Task 2) | Share ingest status API contract only; agree intent enum and session scope in Task 7 docstring/tests |
| Task 17 vs backend paths | **Partial** | Sessions API can start once message persistence contract known (Task 9 touches memory) |
| Tasks 23–28 | **Sequential** | After report path + UI replacements exist (Tasks 14–21); Task 28 last |
| Frontend Tasks 18–22 | **Some parallel** | 18+19 after Task 5; 20 after Task 10; 21 after Task 14 |

## Risks and mitigations

| Risk | Impact | Mitigation |
|------|--------|------------|
| Legacy run/plan code tightly coupled to tests | High | Tasks 27–28; delete obsolete tests rather than maintaining dual paths |
| Session-scoped retrieval breaks existing global `/api/docs` assumptions | Med | Task 2 explicit API deprecation path; integration tests first |
| Parallel ingest race on five-doc cap | Med | Transactional cap check in Task 2; orchestrator joins in Task 3 |
| Report pipeline latency hurts demo | Med | Cap worker scope to session docs; stream stage events early (Task 14) |
| WIP uncommitted UI/backend drift on branch | Med | Implement tasks against SPEC contracts; rebase plan-only commit as needed |

## Open questions — USER-CONFIRMED 2026-12-24

| ID | Status | Decision |
|----|--------|----------|
| Q-01 | USER-CONFIRMED | **Allowed ingest:** plain text and markdown; PDF; DOCX; PPT/PPTX; XLS/XLSX; and similar office/document formats (HTML/RTF/legacy office as extractors support). **No video.** Unsupported types → `failed` with clear error. |
| Q-02 | USER-CONFIRMED | **Router:** Rules-first (`IIntentClassifier`); keywords for report/analyze/compare; default **quick ask** when ambiguous. LLM label optional behind interface, not required for V1 CI. |
| Q-03 | USER-CONFIRMED | **Sessions API:** `GET /api/sessions`, `POST /api/sessions`, `GET /api/sessions/{id}` with messages + document ids/status. Local-first; no cross-device sync promise beyond shared DB. |
| Q-04 | USER-CONFIRMED | **Legacy `/api/tasks`:** Remove plan submit/approve/run product surface entirely once report path ships; **no compatibility shims.** Reuse SSE/deliverable patterns only where V1 needs them. |
| Q-05 | USER-CONFIRMED | **Scope:** Default to all **ready** session documents; per-doc subset chip deferred to V1.1. |
| Q-06 | USER-CONFIRMED | **Injection UX:** Findings on document card when ingest completes; optional compact indicator in left rail. |