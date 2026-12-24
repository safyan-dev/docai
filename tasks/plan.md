# Implementation Plan: DocAI V1

**Source spec:** `spec/SPEC-docai-v1.md` (human approved 2026-12-24)  
**Capability map:** `spec/capability-map.md`  
**Intent:** `docs/intent.md`  
**Task list:** `tasks/todo.md`

## Overview

Deliver V1 as four build slices: **ingest** → **chat-ask** and **report-pipeline** (parallel after ingest) → **sessions-ui**, plus explicit retirement of legacy delegate/plan-approval UX and `/api/tasks` plan endpoints. The repo already has synchronous single-file upload, a working RAG chat SSE path, citation verifier primitives, and a legacy planner/run approval stack that conflicts with the spec.

## Architecture decisions

- **Vertical slices within each module** — Each task ships a testable contract (schema + API + minimal UI hook where relevant) rather than “all backend then all frontend.”
- **Reuse, don’t resurrect** — Report pipeline reuses tools (`SearchDocsTool`, `ReadDocChunkTool`), `CitationVerifier`, deliverable storage, and SSE event patterns from legacy runs; it does **not** expose LLM-authored plans or approval gates.
- **Session as scope boundary** — Documents, messages, and deliverables are keyed to `sessionId`; retrieval and workers never scan global doc lists.
- **Intent routing** — Rules-first classifier (report vs quick ask); ambiguous utterances default to quick ask for demo latency.
- **Legacy retirement** — Remove product-facing plan cards, delegate composer prompts, and `/api/tasks` + `/api/plans/*` approval flow; rewrite evals and integration tests to use fixed ask/report paths.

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
   legacy plan UI + /api/tasks retirement ◄──┘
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

- [ ] Offline eval structural gate still passes or scenarios updated in Task 20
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

### Phase E — Legacy retirement (Tasks 23–26)

- [ ] Task 23: Remove plan/delegate UI and reducer slice
- [ ] Task 24: Remove `/api/tasks` and plan approval endpoints
- [ ] Task 25: Prune unused planner/run approval services (keep reused execution pieces)
- [ ] Task 26: Rewrite eval scenarios and legacy integration tests

### Checkpoint: Complete

- [ ] CI: `dotnet build DocAI.slnx`, both test projects, frontend build, `dotnet run --project evals/DocAI.Evals -- --offline`
- [ ] No references to plan approval in product UI or public API surface

## Parallelization

| Work | Parallel? | Notes |
|------|-------------|--------|
| Tasks 7–10 vs 11–16 | **Yes** (after Task 2) | Share ingest status API contract only; agree intent enum and session scope in Task 7 docstring/tests |
| Task 17 vs backend paths | **Partial** | Sessions API can start once message persistence contract known (Task 9 touches memory) |
| Tasks 23–26 | **Sequential** | After report path + UI replacements exist (Tasks 14–21) |
| Frontend Tasks 18–22 | **Some parallel** | 18+19 after Task 5; 20 after Task 10; 21 after Task 14 |

## Risks and mitigations

| Risk | Impact | Mitigation |
|------|--------|------------|
| Legacy run/plan code tightly coupled to tests | High | Task 26 dedicated; port scenarios incrementally; keep fakes in `DocAI.Contracts` |
| Session-scoped retrieval breaks existing global `/api/docs` assumptions | Med | Task 2 explicit API deprecation path; integration tests first |
| Parallel ingest race on five-doc cap | Med | Transactional cap check in Task 2; orchestrator joins in Task 3 |
| Report pipeline latency hurts demo | Med | Cap worker scope to session docs; stream stage events early (Task 14) |
| WIP uncommitted UI/backend drift on branch | Med | Implement tasks against SPEC contracts; rebase plan-only commit as needed |

## Open questions — resolved for V1 (2026-12-24 approval)

| ID | Decision |
|----|----------|
| Q-01 | **Supported types:** `.txt`, `.md`, `.pdf`, and pragmatic office/HTML via existing `DocumentTextExtractor`; no image OCR in V1 gate. Unsupported types return clear `failed` with message. |
| Q-02 | **Router:** Rules-first (`IIntentClassifier`); keywords for report/analyze/compare; default **quick ask** when ambiguous. LLM label optional behind interface, not required for V1 CI. |
| Q-03 | **Sessions API:** `GET /api/sessions`, `POST /api/sessions`, `GET /api/sessions/{id}` returning message history + document ids/status. Local-first single deployment; no cross-device sync promise beyond shared DB. |
| Q-04 | **Legacy `/api/tasks`:** **Retire** from product API and UI; remove plan submit/approve/run endpoints once report pipeline replaces behavior. Reuse SSE/deliverable patterns, not plan documents. |
| Q-05 | **Scope:** Default to all **ready** documents in the session; per-doc subset selection deferred to V1.1 (no scope chip in V1). |
| Q-06 | **Injection UX:** Show findings on the document row/card when ingest completes; optional compact indicator in left rail. |