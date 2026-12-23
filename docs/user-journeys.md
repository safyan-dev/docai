# RAGLab — User Journeys

**Status:** DRAFT — awaiting review and approval
**Date:** 2026-12-22
**Basis:** UX discovery report + approved MVP plan §UX model. Implementation status per journey step is marked: ✅ live, 🟡 partial, 🔴 placeholder/pending (frontend test cases T-24 merged; T-25/T-26 in-flight unmerged; T-27/T-28/T-29 pending).

## Information architecture (target, T-24 merged)

One workspace, three modes in the top bar, hash-routed (`#/ask`, `#/delegate`, `#/review/:taskId`), left rail (Documents / Tasks / Deliverables), universal right drawer as inspector, progressive disclosure L0 (status) → L1 (narrative) → L2 (raw evidence).

---

## Journey 1 — Ask (existing behavior, extended)

| Step | Experience | Status |
|---|---|---|
| 1.1 Upload documents | Drag/select `.txt`/`.md`; doc appears in the left rail | ✅ |
| 1.2 Select scope | Scope chip: current doc (default), specific docs, or all | 🟡 server-side ✅ (T-06); chip UI in T-25 (in-flight) |
| 1.3 Ask a question | Composer; answer streams token-by-token | ✅ |
| 1.4 See citations | Evidence strip: numbered chips `[1] doc · chunk` | 🟡 backend trace ✅; chips T-25 (in-flight) |
| 1.5 Inspect evidence | Click chip → right drawer shows the source chunk; "retrieved context" details still available | ✅ drawer ✅; chip→drawer wiring T-25 (in-flight) |
| 1.6 Broad answer → delegate | "Delegate this as a task" bridge pre-fills the Delegate composer | 🔴 (not scheduled before T-26/27; backlog item) |
| 1.7 Ask about one passage from Review | Evidence links back to Ask | 🔴 (T-28/T-29 territory) |

## Journey 2 — Delegate (the core new flow)

| Step | Experience | Status |
|---|---|---|
| 2.1 Describe the task | Large composer + example task chips + helper line; scope chip; **no agent configuration anywhere** | 🔴 placeholder (T-26 in-flight) |
| 2.2 Receive a plan | Editable step cards: plain-language action, capability tag (Reader/Analyst/Writer/Verifier), inputs, dependsOn, expected output | 🔴 backend ✅ (T-10/T-11); UI T-26 (in-flight) |
| 2.3 Modify the plan | Edit instruction, reorder, delete, add step; regenerate with feedback; edits never silently re-plan | 🔴 T-26 (in-flight); backend regen = re-POST /api/tasks |
| 2.4 Approve | Explicit Approve & Run button; plan version frozen on approval (`ApprovedBy/ApprovedAt`); post-approval edits require cancel-and-duplicate | 🟡 backend ✅ (submit/approve/discard endpoints, T-12/T-13); UI T-26 (in-flight) |
| 2.5 Watch execution | Per-step status timeline (queued→running→done/failed/retried), live plain-language activity feed, elapsed timers, Cancel | 🟡 backend events ✅ (T-13/T-14/T-16); timeline UI T-27 (pending) |
| 2.6 Handle failures | Failed step shows reason (L1) and raw tool call (L2); Retry-step / Skip actions | 🔴 backend retry (T-17 in-flight) + frontend T-29 (pending) |
| 2.7 Completion | Summary banner: duration, steps, findings counts, conflicts; links to report and follow-up Ask | 🔴 (T-28) |

## Journey 3 — Review (inspect, verify, export)

| Step | Experience | Status |
|---|---|---|
| 3.1 Find past tasks | Task list in rail + Review mode with status filters (Running/Completed/Failed/Drafts) | 🟡 backend `GET /api/runs?status=` ✅; UI placeholder (T-24) |
| 3.2 Timeline tab | Frozen execution audit: per step agent, inputs, tool calls, outputs, retries, timing | 🟡 data ✅ (`GET /api/runs/{id}` + SSE replay); UI T-27/T-28 (pending) |
| 3.3 Findings tab | Finding cards: claim + Verified/Unverified/Conflicting badge + evidence chips; conflicts quoted inline; filter by status | 🟡 backend labels ✅ (T-21); UI T-28 (pending) |
| 3.4 Read the deliverable | Report viewer with provenance header, verification legend, inline citation chips | 🟡 backend MD + endpoints ✅ (T-20); UI T-28 (pending) |
| 3.5 Export | Markdown download with citation appendix + verification legend; optional full tool-call log | 🟡 MD download ✅ (T-20); frontend T-28 (pending); "include tool-call log" 🔴 |
| 3.6 Trust discipline | Unverified findings visibly distinct; conflicts never buried; agent agreement never treated as proof | ✅ backend (deterministic verifier, T-21) |

## Trust model across all journeys

| Layer | Default view | On demand |
|---|---|---|
| L0 Orientation | Task status, progress bar, verification counts | — |
| L1 Narrative | Plain-language activity feed, finding statements + badges | Step descriptions, expected outputs |
| L2 Evidence | Evidence chips on every claim | Full chunk text, retrieval scores, agent path, tool-call args/outputs |

Rules: every claim carries a badge and ≥1 evidence chip or is explicitly Unverified; conflicts are surfaced, not buried; costs visible at L0; approved plan versions are immutable and displayed; Review never rewrites history.

## Edge cases (target behavior, mostly pending)

| Case | Target | Status |
|---|---|---|
| User leaves mid-run | Run continues server-side; return restores timeline from event log | 🟡 backend replay ✅ (T-14); frontend restore T-27 |
| Failed run | Fully auditable in Review, never hidden | 🟡 backend ✅; UI T-28 |
| Huge doc sets | Threshold warning + auto-split before approval | 🔴 (T-29) |
| Upload during a run | Run operates on a frozen doc-set snapshot | ❓ run's InputScope freezes doc ids at plan time; deletion mid-run behavior requires investigation (Q-04) |
| Concurrent tasks | Cap 2 concurrent, rest visibly queued | 🟡 worker concurrency exists; UI cap/queue display pending |
| Plan edit after approval | Not allowed — cancel and duplicate | 🟡 backend immutable ✅; frontend T-29 |
