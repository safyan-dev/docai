# RAGLab — Business Requirements

**Status:** DRAFT — awaiting review and approval
**Date:** 2026-12-22
**Derived from:** the business memo (Agentic Document Workspace) and the BA agent's discovery report. Every requirement below is either carried from the memo or explicitly marked PROPOSED. Nothing is invented silently.

## 1. Target users and jobs-to-be-done

| ID | User | Job to be done |
|---|---|---|
| U-01 | Research/analysis knowledge worker | When I face a question across many documents, I want a grounded answer with exact sources, so I can act without re-reading everything. |
| U-02 | Research/analysis knowledge worker | When I receive a batch of documents, I want to delegate a synthesis task in plain language, review the plan first, and get a deliverable. |
| U-03 | Research/analysis knowledge worker | When execution finishes, I want to inspect what each step did and verify each finding against its source. |
| U-04 | Research/analysis knowledge worker | When claims conflict across documents, I want it flagged, so I do not present a false consensus. |
| U-05 | Technical evaluator / builder | I want the plan → trace → evidence loop demonstrable and auditable. |

## 2. Business value proposition

- **Trust is the moat:** RAG-grade citation discipline applied at *task* level — per-finding source refs, verified/unverified labels, conflict flags.
- **Leverage:** one approval replaces ~20 manual document reads; the unit of value is the deliverable, not the answer.
- **Wedge:** Ask (FR-02) already ships; the risk concentrates in the Delegate loop (FR-03/04/06/07); Review rides on the same evidence model.

## 3. Business requirements (numbered BR-xx)

| ID | Requirement | Source | Status |
|---|---|---|---|
| BR-01 | Users can upload and manage a corpus of text documents that both RAG and agents can access. | Memo FR-01 | CONFIRMED direction; implementation partial (no collections) |
| BR-02 | Users can ask questions and receive answers grounded in their documents with citations. | Memo FR-02 | CONFIRMED; implemented |
| BR-03 | Users can delegate complex document tasks by describing the outcome, never by configuring agents. | Memo FR-03 + core principle | CONFIRMED |
| BR-04 | The system plans, assigns, executes, and validates delegated work with specialized agents. | Memo FR-04 | CONFIRMED |
| BR-05 | Users can approve or modify a generated plan before anything executes. | Memo FR-03 | CONFIRMED |
| BR-06 | Users can inspect execution (steps, tool calls, failures, retries, cost) during and after runs. | Memo FR-07 | CONFIRMED |
| BR-07 | Findings are evidence-backed: citations resolve to source chunks; unverified findings are visibly distinct. | Memo §5 trust requirements | CONFIRMED |
| BR-08 | Conflicting evidence is identified and surfaced, never silently resolved. | Memo §5 | CONFIRMED |
| BR-09 | The system protects against prompt injection from uploaded documents. | Memo FR-06 | CONFIRMED |
| BR-10 | The MVP minimizes scope to what proves the delegation loop; everything else is postponed with explicit triggers. | Memo §7/§8 + user instruction ("reduce to core MVP") | CONFIRMED |

## 4. Assumptions requiring validation (OPEN)

| ID | Assumption | Validation plan |
|---|---|---|
| A-01 | Users' material is text-friendly and convertible (`.txt`/`.md` suffices for MVP). | First real usage sessions; revisit trigger: ≥3 of first 10 users bring non-text docs. |
| A-02 | A Gemini Flash-class model can generate *executable* plans (≥50% approved unedited). | Planner quality spike (T-30/T-32 territory) — **not yet run**. |
| A-03 | Per-claim verified/unverified labels change user judgment enough to justify the verification pass. | Concierge test with labeled vs unlabeled reports — **not yet run**. |
| A-04 | Data-fencing + read-only tools contain prompt injection (behavioral compliance = 0). | Red-team suite (T-31) against the real LLM — **fixtures exist, behavioral gate not run**. |
| A-05 | Multi-step runs justify ~3–5× the cost/latency of one RAG answer. | Cost/latency baseline — **not yet run**. |
| A-06 | Single-user local deployment is acceptable for v1. | Re-validate before any shared deployment. |

## 5. Postponement register (with re-entry triggers)

| Item | Trigger to revisit |
|---|---|
| Sandboxed code execution (mini-sandbox) | Agents demonstrably need computation/table math |
| PDF/DOCX/OCR ingestion | ≥3 of first 10 users bring non-text docs |
| Parallel execution beyond cap 3 / sub-agents | Long tasks (>5 min) become the norm; flat-run data shows a ceiling |
| Pause/resume, cross-restart task continuation | Users report losing long runs as painful |
| Automated eval harness as a feature | CI or >2 contributors |
| Rich deliverables (PDF/DOCX/charts) | First enterprise evaluator |
| Multi-user, auth, permissions | Shared deployment decision |
| Web/external retrieval tools | Closed-corpus delegation validated |
| Durable orchestration (external queue) | Task size exceeds in-process limits |
