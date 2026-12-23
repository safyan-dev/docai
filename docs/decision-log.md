# RAGLab — Decision Log

**Status:** DRAFT — decisions D-01..D-12 were made during discovery/implementation and are recorded here for formal review; D-13..D-15 are PROPOSED and need human approval.
**Date:** 2026-12-22

| ID | Decision | Rationale | Status |
|---|---|---|---|
| D-01 | Lightweight custom C# orchestrator on the existing `IChatClient`; **no** Semantic Kernel / Microsoft.Extensions.AI agent framework | The 78-line hand-rolled OpenAI-compatible client is clean; SK's abstractions would replace the thing being learned; MVP orchestration semantics are simple and bounded. Tool calling was added to the client directly (~`backend/Llm/IChatClient.cs`, `ChatTool.cs`). | Implemented — CONFIRMED direction |
| D-02 | SSE for execution monitoring, **not** SignalR | Existing proven SSE pattern on both sides; per-run `GET /api/runs/{id}/events` with snapshot-then-live replay covers MVP. Implemented in `backend/Monitoring/EventHub.cs`. | Implemented — CONFIRMED direction |
| D-03 | Flat two-layer orchestration: orchestrator + fixed typed workers; sequential-first DAG with bounded parallelism (cap 2–3); **no sub-agent delegation in MVP** | Sub-agents multiply state/cost/failure modes before the delegation loop is validated; `delegate_subtask` step type reserved in schema for later. | Implemented (sequential only so far) — CONFIRMED |
| D-04 | MVP ships a **read-only tool catalog** (`search_docs`, `read_doc_chunk`, `summarize` [+ `compare`, `verify_claim` in schema]); **sandboxed code execution deferred to Phase 2** | No core MVP task needs code execution; mini-sandbox profile (10s, one-at-a-time, macOS+Docker Desktop, CLI-only) adds deployment fragility. Integration assessed as feasible via a C# subprocess shim behind `IToolExecutor`. | Implemented (read-only) — CONFIRMED |
| D-05 | Evaluation harness is an **engineering DoD**, not a user-facing feature | Users don't buy eval harnesses; golden set + red-team gates protect trust. | Agreed — NOT YET BUILT (T-30..T-33) |
| D-06 | One workspace, three modes (Ask/Delegate/Review), hash routing, no router/state libraries for MVP | The three interactions share one object graph; continuity beats page separation; zero-dep keeps the portfolio honest. | Implemented (T-24) — CONFIRMED |
| D-07 | Plan approval is a **mandatory gate**; approved plans immutable; edits require cancel-and-duplicate | Trust and audit integrity; backend enforces via `PlanStateMachine`. | Implemented — CONFIRMED |
| D-08 | Verification labels (Verified/Unverified/Conflicting) are **deterministic** (citation resolution + span containment), never LLM-judged for MVP; conservative labeling | A wrong "Verified" is worse than none; deterministic checks are cheap and testable. | Implemented (T-21) — CONFIRMED |
| D-09 | Conversation memory persisted to Postgres (`chat_sessions`, `chat_messages`); in-memory store replaced | Sessions must survive restarts; prerequisite for durable runs. | Implemented (T-07) — CONFIRMED |
| D-10 | Test-first workflow: one test case = one worktree branch = one PR titled exactly `T-xx <title>`; red→green; fixes as `T-xx-fix` PRs | Traceability and reviewability of agent-produced work. | Process — CONFIRMED |
| D-11 | Integration tests share ONE `WebApplicationFactory` host per collection (`RagLabApp` fixture) with per-class `ResetAsync()` | `WebApplicationFactory` resolves hosts through a process-wide static diagnostic listener; multiple factories cross-capture hosts. | Implemented — CONFIRMED |
| D-12 | `.txt`/`.md` only for MVP; PDF/DOCX deferred with re-entry trigger | Parser/OCR rabbit hole; validate demand first. | CONFIRMED deferral |
| D-13 | **PROPOSED:** Add an explicit plan-quality gate before frontend polish: run the planner-quality spike (10 canonical tasks, % executable unedited) before completing T-27/T-28 | If planner output is poor, plan-card UX polish is premature; memo says validate before building more. | Needs approval |
| D-14 | **PROPOSED:** Fix the flaky event-order test by making T-20's `deliverable` event part of T-16's expected event sequence (or asserting the tail independently of ordering) | The race comes from two PRs asserting the same event stream differently; the sequence is deterministic by design, the assertion is stale. | Needs approval |
| D-15 | **PROPOSED:** Merge the three in-flight branches (T-17 retry, T-25 Ask upgrades, T-26 Delegate composer) after this documentation review, as the first act of resumed implementation — they were red→green completed by their agents but never integrated | Preserves completed work; avoids re-doing it; each was built test-first against the same suite. | Needs approval |

## Decisions explicitly deferred (not re-litigated without new evidence)

- Multi-user/auth/CORS hardening (current: `AllowAnyOrigin`, no identity) — security debt noted in `implementation-status.md`.
- External durable queue (Hangfire/Quartz/Redis) — in-process worker + Postgres claims suffice at MVP scale.
- LLM provider swap beyond Gemini OpenAI-compatible endpoint — `IChatClient` is the seam.
