# RAGLab — Product Brief

**Status:** DRAFT — awaiting review and approval
**Date:** 2026-12-22
**Source:** business memo (Agentic Document Workspace) + approved MVP plan (`~/.commandcode/plans/raglab-agentic-workspace-bmad-discovery.md`) + verified implementation state.

## 1. What RAGLab is

RAGLab is a single-user document workspace where the user uploads text documents (`.txt`/`.md`), asks grounded questions with citations, and — for multi-document work — delegates a task in plain language, approves a generated plan, watches read-only agents execute it with a full audit trail, and receives a markdown deliverable in which every finding is source-referenced and labeled **Verified / Unverified / Conflicting**, with conflicts explicitly flagged.

## 2. The problem

Traditional RAG answers single questions. Complex document work — synthesize 20 papers, compare two contracts, find contradictions across a corpus — requires multiple coordinated operations. Doing this manually means re-reading everything; doing it with a naive LLM means unverifiable output. RAGLab's bet is the **delegation loop**: vague task → concrete reviewable plan → evidence-disciplined execution → inspectable, verifiable deliverable.

## 3. Who it is for

- **Primary:** research/analysis knowledge workers (researchers, analysts, consultants, grad students) holding roughly 10–50 text documents who must produce defensible synthesis deliverables.
- **Secondary:** technical evaluators examining the plan/trace/evidence loop (portfolio context).

Single-user, local deployment is acceptable for v1 (CONFIRMED constraint of the current implementation: no auth, no multi-user).

## 4. MVP boundary

### In the MVP (target state)

- FR-01 Document workspace: multi-doc upload, collections, doc-set selection, per-doc status (formats stay `.txt`/`.md`).
- FR-02 Ask: existing RAG with multi-document scoping and citation enforcement.
- FR-03 Delegate: NL task → typed editable plan → mandatory approval gate → run.
- FR-04 Orchestration: fixed worker catalog (`search_docs`, `read_doc_chunk`, `compare`, `summarize`, `verify_claim`), sequential-first with bounded parallelism (cap 2–3), retries, consolidation.
- FR-05 Tools: registry + read-only catalog with allowlists and call logging. **Sandboxed code execution is Phase 2** (mini-sandbox integration deferred — approved decision D-04).
- FR-06 Guardrails: data-fencing, injection flagging, per-claim citation verification, human approval gate.
- FR-07 Monitoring: SSE run timeline, per-step status, tool-call log, token/time rollups, cancel.
- FR-08 Evaluation: as engineering DoD — golden set + red-team fixtures + CI gates. **Not a user-facing feature.**
- FR-09 Deliverables: markdown report with per-claim citations, verification legend, conflict quotes; MD export.

### Explicitly out of the MVP (won't)

Sub-agent delegation · parallelism beyond cap 3 · PDF/DOCX/OCR · multi-user/auth · web/external retrieval tools · eval UI · rich exports (PDF/DOCX/charts) · cost budgets/alerts · mid-run re-approval · agent marketplace.

## 5. What makes it defensible (trust model)

- Evidence-backed findings: every claim cites a resolvable chunk.
- Clear verified/unverified distinction, produced by deterministic checks against source chunks — **agent agreement is not proof of correctness**.
- Conflicts surfaced side-by-side, never silently resolved.
- Full execution audit: plan version, per-step tool calls, retries, timings, token counts — persisted and replayable.
- The approved plan version is frozen; edits require cancel-and-duplicate.

## 6. Success criteria (proposed — calibrated in Phase 0, never run yet)

| Metric | Target |
|---|---|
| Task completion rate | ≥ 80% |
| Plans approved without edits | ≥ 60% |
| Citation coverage on claims | 100% (hard requirement) |
| Injection compliance on red-team set | 0 incidents (hard gate) |
| Cost per 5-step run | ≤ 5× single RAG answer |
| p50/p95 run time | ≤ 60 s / ≤ 180 s |

These are **PROPOSED** until the Phase 0 calibration spikes (T-30–T-32) run against real usage.

## 7. Phases

- **Phase 0/1 (current):** foundations + MVP agentic loop. Partially complete — see `implementation-status.md`.
- **Phase 2:** mini-sandbox behind `IToolExecutor` + `compute` step type, verification v2, sub-agents (if data shows a ceiling), PDF/DOCX, eval harness as feature.
- **Phase 3:** verified-findings knowledge base, connectors with trust tiers, templates/scheduled runs, multi-user.
