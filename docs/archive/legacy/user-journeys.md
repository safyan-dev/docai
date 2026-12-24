# DocAI — User Journeys

**Status:** DRAFT — rewritten 2026-12-23 for the **chat-first single-session surface (D-20)**. Implementation basis: `docs/ux-spec-chat-first.md`; message-type IDs (M-01..M-08) and test cases T-34..T-37 refer to that spec. Frontend state: the current UI still runs the T-24 three-mode shell; the chat-first surface is **specified, pending T-34+**.

## Superseded IA (historical note)

Before D-20 (confirmed 2026-12-23) the workspace was **one workspace, three modes** in the top bar, hash-routed (`#/ask`, `#/delegate`, `#/review/:taskId`), with a left rail (Documents / Tasks / Deliverables), a universal right drawer, and L0→L1→L2 progressive disclosure (T-24..T-29). That IA is **superseded for the MVP surface**: the Ask/Delegate/Review mode separation hid the product's core loop behind a document-selection gate and three empty-state deserts. Delegate and Review collapse into the chat stream as rich message types (plan cards, progress cards, deliverable cards); the document library persists as a supporting rail; the evidence drawer survives as the inspector. The journeys below describe the target surface; the mode-based tables are retained at the end of this file for provenance only.

## Information architecture (target, D-20 / T-34+)

One session, one chat column (`#/` is the only route). Supporting surfaces: left rail (Documents with per-file pipeline status, Runs live/recent, motion preference), right evidence drawer (chunk inspector). Everything the user does — drop documents, ask, delegate, approve, watch, export — happens as message types in one stream.

---

## Journey 1 — Drop documents and get grounded answers

| Step | Experience | Status |
|---|---|---|
| 1.1 Add documents | Drag & drop `.txt`/`.md` onto the chat column or composer (or the rail's `+ Add documents` for keyboard/multi-select); one **M-02** message appears with a row per file | 🔴 spec T-34 |
| 1.2 Watch ingestion | Per-file rows move `queued → processing → ready` (honest MVP label for the synchronous chunk+embed; four-phase split deferred) or land `failed` with the exact backend reason ("Only .txt and .md files are supported") | 🔴 spec T-34 |
| 1.3 Set scope | Composer scope summary ("Scope: all documents (N)") opens a checkbox popover; default all | 🔴 spec T-34 (server-side scoping ✅ T-06) |
| 1.4 Ask | Type in the composer, `Enter`; question renders as **M-01**; answer streams as **M-03** | 🟡 behavior ✅ (T-25), container change pending |
| 1.5 See citations | Numbered evidence chips `[1] doc · chunk` under the answer; empty-source answers carry an explicit "No sources retrieved" marker | 🟡 chips ✅ (T-25), restyle + marker pending |
| 1.6 Inspect evidence | Chip → evidence drawer focused on that chunk, retrieval score shown; `Escape` returns focus to the chip | 🟡 drawer ✅, focus-trap formalization in T-36 |
| 1.7 Stop mid-answer | `Stop` aborts the stream; the partial answer stays with a "stopped" marker | 🔴 spec T-34 |
| 1.8 Latency/cost transparency | Stats line: retrieval ms, first token, prompt tokens, memory turns | 🟡 ✅ (T-25), tokenized in T-37 |

## Journey 2 — Delegate a task and watch it run ("analyze all of these in parallel")

| Step | Experience | Status |
|---|---|---|
| 2.1 Express the task | Plain language in the composer. The intent suggestion line ("This sounds like a task to delegate — Plan this instead") or the `Plan a run` toggle converts the draft; no mode switch, no leaving the chat (server-side router = deferred Q-06) | 🔴 spec T-35 |
| 2.2 Receive a plan | **M-04** plan-proposal card: goal, per-step cards (title, capability tag Reader/Analyst/Writer/Verifier, documents read, dependsOn, editable instruction) | 🟡 logic ✅ (T-26 + T-10/T-11), inline card pending |
| 2.3 Modify the plan | Edit instruction, reorder, add/delete steps inline; Regenerate re-plans and the old card collapses to `superseded` (read-only at L2); edits never silently re-plan | 🟡 edits ✅ (T-26), superseded state new |
| 2.4 Approve | `Approve & run` walks the mandatory gate (submit → approve → run, backend-enforced D-07); the card freezes with "Plan is approved — cancel the run and re-describe the task to change it" | 🟡 backend ✅ (T-12/T-13); frozen-card-in-chat pending |
| 2.5 Watch execution | **M-05** run progress card streams in the chat: L0 badge + progress bar ("Step 2 of 5") + tokens + elapsed clock; L1 per-step rows (live status, retry attempts, which documents each step reads, per-step elapsed) + plain-language activity feed; live-region announcements for step starts/retries/completion | 🟡 derivations ✅ (T-27), inline card + announcements pending (T-36) |
| 2.6 Handle failures | `run.failed`: card badge → Failed, failing step + first-line reason inline, raw output at L2, "Retry as new plan" refills the composer; timeline stays fully auditable | 🟡 backend ✅ (T-17), in-card treatment pending |
| 2.7 Cancel | Two-step inline `Cancel run` (press → "Confirm cancel?"): in-flight attempt aborts at the step boundary, rows settle `skipped` (D-19), second-cancel 409 explained without breaking the card | 🟡 backend ✅ (T-19); UI pending; today's reducer ignores `run.cancelled` |
| 2.8 Reload mid-run | Run continues server-side; on return the rail's Runs section + a restore message re-attach the card, and the snapshot-then-live replay converges to identical rows | 🟡 backend replay ✅ (T-14); reattachment pending (T-36) |

## Journey 3 — Receive, verify, and export the deliverable

| Step | Experience | Status |
|---|---|---|
| 3.1 Report arrives | The `deliverable` event materializes **M-06** in the same session: title, provenance line (plan/run ids, documents sourced) | 🟡 backend ✅ (T-20), card pending |
| 3.2 Verify at a glance | Verification legend + summary chips from structured counts: `✓ Verified n · ○ Unverified n · ⚡ Conflicting n` — deterministic checks (T-21), never agent opinion; missing data renders "Verification data unavailable", never fake zeros | 🟡 chips ✅ (T-28), card pending |
| 3.3 Inspect claims | Evidence chips per reference → drawer at the exact chunk; conflicts are quoted side-by-side in the report body, never summarized away; every claim carries a badge + ≥1 chip or is explicitly Unverified | 🟡 backend ✅, card pending |
| 3.4 Export | `Export markdown` (download endpoint with citation appendix) and `Copy markdown` (clipboard with fallback) | 🟡 backend ✅ (T-20), card pending |
| 3.5 Deep audit | L2 "Full audit" disclosure on the run card replays the complete event log; execution detail from `GET /api/runs/{id}`; Review never rewrites history | 🟡 data ✅ (T-14/T-27), disclosure pending |
| 3.6 Failed runs | Never fake a report: a failed/cancelled run renders no deliverable card — the run card carries the terminal truth | 🟡 gating logic ✅ (T-28), in-chat pending |

## Trust model across all journeys (unchanged by the pivot)

| Layer | Default view | On demand |
|---|---|---|
| L0 Orientation | Run badge, progress bar, verification counts, token/cost transparency | — |
| L1 Narrative | Activity feed, step descriptions, finding statements + badges | Step instructions, expected outputs |
| L2 Evidence | Evidence chips on every claim | Full chunk text, retrieval scores, raw outputs, full audit replay |

Rules: every claim carries a badge and ≥1 evidence chip or is explicitly Unverified; conflicts are surfaced, not buried; approved plan versions are immutable and displayed as frozen; the audit is append-only.

## Edge cases (target behavior)

| Case | Target | Status |
|---|---|---|
| User leaves mid-run | Run continues; restore message + rail re-attach the progress card | 🟡 backend ✅; UI T-36 |
| Failed run | Fully auditable in the stream, never hidden; recovery via "Retry as new plan" | 🟡 backend ✅; UI T-36 |
| Huge doc sets | >20-doc scope warning (non-blocking) stays at plan time | 🟡 carried from T-29 into M-04 (T-35) |
| Upload during a run | Allowed; the run operates on its frozen doc-set snapshot; the upload message states it | 🟡 plan-time freeze ✅; Q-04 deletion-mid-run still open |
| Concurrent tasks | Runs queue server-side; the rail's Runs section shows live/recent; concurrent progress cards render in-stream | 🟡 worker concurrency ✅; rail pending |
| Plan edit after approval | Not allowed — cancel and re-describe (frozen guard) | 🟡 backend ✅; in-chat guard T-35 |
| Stale session restore | Session id persists in `localStorage`; in-flight runs re-attach via restore message | 🔴 spec T-34/T-36 |
| SSE stream loss | Run card enters `reconnecting` with `Retry now`; REST snapshot keeps L0 truthful | 🔴 spec T-36 |

---

## Historical — the mode-based flows (superseded by D-20, retained for provenance)

> The three tables below describe the T-24..T-29 implementation (current `main`). They are kept because the backend behavior they exercised (plan gate, SSE monitoring, verification) is unchanged; only the container died.

### Journey 1 (old) — Ask mode (`#/ask`)

Upload in rail → select doc → scope chip (T-25) → composer answer streams → evidence chips → drawer. Status at supersession: live; per-doc chat gates and "Select a document first" disabled states were the known UX debt that D-20 removes.

### Journey 2 (old) — Delegate mode (`#/delegate`)

Task composer + example chips + scope chips (T-26) → editable plan cards → `Approve & run` → navigated **away** to `#/review/:id`. Frozen-plan guard + >20-doc warning (T-29). The mode hop between "approve" and "watch" is the seam D-20 eliminates.

### Journey 3 (old) — Review mode (`#/review[/:id]`)

Task list with status filters (T-28) → Timeline (T-27 monitor) / Findings (T-28 deliverable viewer) tabs → export. Trust dots in rail (T-29). The task list survives as the rail's Runs section; the tabs survive as L0/L1/L2 levels of the run and deliverable cards.
