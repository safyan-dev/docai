# RAGLab — Functional Requirements & Traceability

**Status:** DRAFT — awaiting review and approval
**Date:** 2026-12-22
**Notation:** Each requirement has a stable ID (`FR-xx.n`). Traceability status against the current implementation (verified 2026-12-22):

- ✅ **Implemented & aligned** — behavior exists and matches the requirement; proven by merged test case(s).
- 🟡 **Partially implemented** — some behavior exists; gaps listed.
- 🔴 **Not implemented** — nothing exists yet.
- ❓ **Requires investigation** — existence or correctness uncertain.
- 🟠 **Implemented but misaligned** — behavior exists but contradicts the requirement or the approved product intent.

Test cases are the T-xx identifiers from the approved MVP plan. "In-flight" = branch pushed, PR not merged (paused work, preserved).

---

## FR-01 Document Workspace

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-01.1 | Upload and manage multiple documents (`.txt`/`.md`) | ✅ | `backend/Documents/DocumentIngestionService.cs`, `POST/GET/DELETE /api/docs` (T-05) |
| FR-01.2 | Organize documents into collections | 🔴 | No `collections` entity/table exists (verified: `backend/data/` has no Collection entity). Planned in architecture; never scheduled as a test case. |
| FR-01.3 | Make documents accessible to RAG and agents | ✅ | `IVectorSearch`/`IDocumentRepository` with scope params (T-06); tools `search_docs`/`read_doc_chunk` (T-15) |
| FR-01.4 | Support common document formats | 🟠 | Only `.txt`/`.md`, enforced by endpoint + DB check constraint. This is a **CONFIRMED deferral** (product-brief §4), so requirement wording should be amended to match, or PDF/DOCX scheduled. |
| FR-01.5 | Per-document pipeline status + doc-set selection | 🟡 | Multi-doc selection works (T-06 scope param, T-24/T-25 frontend); upload status is implicit ("Indexed"), no queued/chunking/embedding states. |

## FR-02 Document Question Answering (Ask)

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-02.1 | Ask questions about uploaded documents via RAG | ✅ | `backend/Rag/RagPipeline.cs`, `POST /api/chat` SSE (original prototype, preserved) |
| FR-02.2 | Multi-document scoping | ✅ | `ChatReq.DocumentIds` honored server-side (T-06); frontend scope chip (T-25 in-flight) |
| FR-02.3 | Source citations and references | ✅ | `RagPromptBuilder` citation instruction; `TraceEvent` sources; evidence chips (T-25 in-flight) |
| FR-02.4 | Document summaries | 🔴 | A `summarize` tool exists for agents (T-15), but there is no user-facing "summarize this document" flow. |
| FR-02.5 | Refusal when the answer is not in the documents | ✅ | System prompt instruction + golden-set no-answer post-conditions planned (T-30, not run) |
| FR-02.6 | Conversation memory survives restarts | ✅ | `DbConversationSessionStore`, `chat_sessions`/`chat_messages` tables (T-07) |

## FR-03 Task Delegation (Delegate)

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-03.1 | Accept natural-language task descriptions | ✅ | `POST /api/tasks {task, documentIds?}` (T-11) |
| FR-03.2 | Determine whether a task requires RAG, one agent, or multiple agents | 🟡 | The Planner always produces a multi-step plan from the fixed catalog; there is no explicit router that answers a trivial task with a direct RAG call instead of a plan. |
| FR-03.3 | Automatically generate an execution plan (steps, agents, tools, target docs) | ✅ | `backend/Orchestration/Planner.cs` + `PlanSchema.cs` with typed validation (T-10/T-11) |
| FR-03.4 | Identify subtasks and agent responsibilities | ✅ | Steps carry Agent (fixed catalog), tools, dependsOn, InputScope |
| FR-03.5 | Users can approve, modify, or reject the plan before execution | ✅ | `POST /api/plans/{id}/submit|approve|discard`; approval requires clean `PlanValidator` result; approved plans immutable (T-12); edit/regenerate UX (T-26 in-flight) |
| FR-03.6 | Plan quality gate: ≥50% of plans approved unedited | ❓ | Metric defined but never measured (needs T-30/T-32 calibration) |

## FR-04 Agent Orchestration

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-04.1 | Execute tasks with specialized agents from a fixed catalog | ✅ | `RealStepExecutor` + `StepRunner`; catalog: retriever/analyzer/writer/verifier with tools `search_docs`, `read_doc_chunk`, `compare`, `summarize`, `verify_claim` |
| FR-04.2 | Sequential execution | ✅ | `StepRunner.ExecuteStepsAsync` strict order + context chaining (T-16) |
| FR-04.3 | Parallel execution of independent steps (cap 2–3) | 🔴 | Not implemented (T-18 pending) — by design, sequential-first |
| FR-04.4 | Sub-agent delegation | 🔴 | **CONFIRMED deferral** out of MVP (decision D-03); plan schema reserves the extension |
| FR-04.5 | Share task context and results between agents | ✅ | Step N+1's prompt carries step N's output; step outputs persisted (T-16) |
| FR-04.6 | Iterative execution, retries, termination conditions | 🔴/🟡 | Retry policy NOT implemented (T-17 in-flight, unmerged); termination = fail-fast today; cancel exists (T-13) but step-boundary cancellation semantics are T-19 (pending) |
| FR-04.7 | Consolidate agent outputs into final deliverables | ✅ | `IConsolidator`/`DeliverableBuilder` hook after completion (T-20) |

## FR-05 Tool Execution and Sandboxing

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-05.1 | Agents use registered tools | ✅ | `backend/Tools/ToolRegistry` with allowlist enforcement + call logging (T-15) |
| FR-05.2 | Execute generated code in an isolated environment | 🔴 | **CONFIRMED deferral** to Phase 2 (decision D-04): mini-sandbox assessed feasible via C# subprocess shim, but no MVP task needs code execution |
| FR-05.3 | Enforce tool permissions and execution limits | 🟡 | Allowlists enforced; execution limits (rate/output caps) only partially (structured errors, no budget caps) |
| FR-05.4 | Capture tool inputs, outputs, and errors | ✅ | Registry call log (in-memory); persistence of tool_calls table NOT done (architecture had a `tool_calls` table — not created; audit currently lives in SSE events + execution rows) ❓ verify whether tool-call-level history survives restarts |

## FR-06 Guardrails and Verification

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-06.1 | Validate agent inputs and outputs | 🟡 | Plan validation (T-10) + citation verification (T-21); generic output validation limited |
| FR-06.2 | Protect against prompt injection from uploaded documents | 🟡 | `InjectionScanner` at ingest + `GuardedPromptBuilder` data-fencing (T-22). **Structural defenses only** — behavioral compliance against the real LLM is untested (T-31 red-team gate pending). |
| FR-06.3 | Enforce tool execution permissions | ✅ | Registry allowlist per caller (T-15) |
| FR-06.4 | Verify important findings against original documents | ✅ | `CitationVerifier`: citations must resolve; conservative Verified labels; conflicting quotes captured (T-21, deterministic rules) |
| FR-06.5 | Identify unsupported or conflicting claims | ✅ | Unverified-with-reason + Conflicting with both sources quoted (T-21); labels surface in deliverable legend (T-20) |
| FR-06.6 | Human approval for sensitive operations | 🟡 | Plan approval gate exists; "sensitive operation" classification beyond plan approval is undefined — OPEN QUESTION Q-03 |

## FR-07 Execution Monitoring

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-07.1 | Show workflow execution progress (live) | ✅ | `EventHub` + `GET /api/runs/{id}/events` SSE: snapshot-then-live, bounded replay (T-14) |
| FR-07.2 | Display individual agent statuses | ✅ backend / 🔴 frontend | Step lifecycle events exist; **no frontend run-timeline UI** (T-27 pending; ReviewView is a placeholder) |
| FR-07.3 | Inspect agent inputs, outputs, tool calls | 🟡 | Execution rows expose instruction/output via `GET /api/runs/{id}`; tool-call drill-down UI missing (T-28 pending) |
| FR-07.4 | Track failures, retries, execution history | 🟡 | Failures tracked; history persisted; retry UI/log pending T-17/T-28 |
| FR-07.5 | Track token consumption and execution costs | 🟡 | Prompt/completion tokens recorded per execution and rolled up per run (T-13/T-16); no cost/USD estimate, no durations on rows (T-23 pending) |
| FR-07.6 | Cancel runs | 🟡 | `POST /api/runs/{id}/cancel` + worker stop-claiming (T-13); step-boundary semantics T-19 pending |

## FR-08 Testing and Evaluation

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-08.1 | Reusable agent test cases (test harness) | 🟡 | 191 unit + 58 integration tests with fakes; test-case catalog T-01..T-33 drives development. Reusable *agent evaluation* harness not built |
| FR-08.2 | Evaluate agent outputs / task completion | 🔴 | Golden set + rubric judge planned (T-30/T-32), not started |
| FR-08.3 | Test multi-agent workflow reliability | 🟡 | Workflow mechanics tested (T-13/16/20); reliability metrics (completion rate) not measured |
| FR-08.4 | Test retrieval and answer quality | 🔴 | Golden QA set from `sample-faq.md` + hit@4/MRR baselines (T-30) not started |
| FR-08.5 | Test guardrails and tool permissions | 🟡 | Guardrail fixtures exist as structural tests (T-21/T-22); behavioral red-team gate (T-31) not started |
| FR-08.6 | Regression testing / CI | 🔴 | **No CI workflows exist** (T-33 not started). Tests run locally only. |

## FR-09 Deliverables

| ID | Requirement | Status | Evidence / Gap |
|---|---|---|---|
| FR-09.1 | Generate consolidated reports from step outputs | ✅ | `DeliverableBuilder` + `IConsolidator` hook (T-20) |
| FR-09.2 | Structured findings and comparison tables | 🟡 | Findings with labels yes; comparison tables not structured (report is markdown prose) |
| FR-09.3 | Include source document references | ✅ | `references_json` persisted; citation appendix in export (T-20) |
| FR-09.4 | Review and export results | 🟡 | MD download endpoint exists (T-20); frontend deliverable viewer/export UI pending (T-28) |

## Cross-cutting gaps and contradictions (summary)

1. **Collections (FR-01.2) never scheduled** — architecture planned them; no test case created the table. Either schedule or amend FR-01.
2. **FR-01.4 wording contradicts the approved deferral** — amend to "text formats for MVP".
3. **No CI** — all 249 tests run locally only; regression safety currently depends on agent discipline.
4. **One flaky failing test on main** — `SequentialRunTests.SequentialRun_CompletesInPlanOrder_...` races T-20's `deliverable` event against the event-order assertion (fails intermittently after the T-20 merge). Remediation required.
5. **Three in-flight unmerged branches** (T-17 retry, T-25 Ask upgrades, T-26 Delegate composer) — preserved, not merged, pending the documentation review.
6. **Phase-0 calibration spikes never ran** (planner quality, cost/latency, injection behavioral compliance, label usefulness) — A-02..A-05 remain unvalidated assumptions.
