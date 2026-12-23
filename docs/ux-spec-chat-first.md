# DocAI — UX Spec: Chat-First Single-Session Surface

**Status:** SPEC — implementation-ready design for the D-20 pivot (confirmed 2026-12-23). This document specifies; it does not implement. Build agents follow it as test cases T-34+ (§14).
**Design methodology:** the `design` skill (register: PRODUCT; composition from the Operate + Monitor work pattern; anti-slop gate; accessibility floor; token-first system). Design context lives in `.commandcode/design/brief.md`.
**Backend truth verified against:** `backend/Program.cs`, `backend/Monitoring/EventHub.cs`, `backend/Orchestration/{StepRunner,RunWorker,PlanSchema,PlanStateMachine,IConsolidator}.cs`, `backend/Documents/DocumentIngestionService.cs` on 2026-12-23. Every endpoint and event named below exists on `main`.

---

## 1. Scope and truthfulness

**Specified here (build agents implement):**
- The replacement IA for the MVP surface: one chat session + supporting document rail + evidence drawer (D-20).
- A complete message-type inventory with anatomy, states, and data sources (§7).
- Layout, interaction, keyboard, and accessibility spec (§8–§9).
- The full token system as CSS custom properties with exact values (§10).
- Build plan T-34..T-37 with acceptance criteria (§14).

**Explicitly deferred (stated, not faked):**
- Session-list UI and cross-reload chat rehydration (no `GET /api/sessions` endpoint exists; §6).
- Per-phase upload status streaming (chunking/embedding happen synchronously inside `POST /api/docs`; §7.2).
- Surfacing ingest-time injection findings (the scanner runs and `InjectionFindings` is computed, but `POST /api/docs` returns only `{id, name, chunks}` — the findings never leave the server; §7.2, follow-up item).
- Server-side task router (Q-06 open): the "analyze all in parallel" fast path is a client-side intent suggestion, not a magic router (§7.4).
- Sub-agent delegation, PDF/DOCX, rich exports, cost budgets (product-brief §4 "won't" — unchanged).

**Naming:** "chat column" = the message stream + composer. "Rail" = the left document/run list. "Evidence drawer" = the right inspector (the existing `ChunkDrawer`, adapted). Message types are `M-01`..`M-08`.

---

## 2. What dies, what survives (IA disposition)

D-20 supersedes D-06's three-mode IA on the MVP surface. Disposition of every current frontend artifact:

| Artifact | Disposition | Why |
|---|---|---|
| `WorkspaceShell.jsx` mode switch (`#/ask`/`#/delegate`/`#/review`) | **Deleted.** Replaced by `ChatWorkspace.jsx`: one route, `#/`. | Modes were containers for what are now message types. |
| `ChatView.jsx` (Ask mode) | **Replaced** by the chat column; its composer, evidence chips, `trace`/`stats` rendering, and the reveal pump (`useWorkspace.send`) are reused inside the new message components. | The behavior survives; the container does not. |
| `DelegateView.jsx` (Delegate mode) | **Deleted as a view; collapsed into `M-04` (plan-proposal card).** Its editable-step-card logic, scope chips, example tasks, frozen-plan guard, and `delegate` reducer slice carry over into the card's inline editor. | Delegation is the product and belongs in the conversation. |
| `ReviewView.jsx` Review mode (task list + Timeline/Findings tabs) | **Deleted as a mode; collapsed into `M-05`/`M-06`.** The timeline/feed/progress derivations (`deriveTimeline`, `deriveFeed`, `deriveProgress`) move to the run card. The Findings panel logic becomes the deliverable card. The **task list** shrinks to the rail's Runs section (§4.1); the **full audit replay** (per-event history) becomes an L2 view of the run card (§7.5). | Watching a run is now an inline chat activity; deep audit stays available without leaving the session. |
| `LeftRail.jsx` | **Kept, redesigned** as the supporting rail (§4.1): Documents (with per-file pipeline status dots) + Runs (live/recent). The emoji headings (`📚 🗂 📦`) are removed (reflexes gate: no emoji copy). | D-20: the library persists as a supporting surface, not the star. |
| `ChunkDrawer.jsx` | **Kept, adapted** into `EvidenceDrawer.jsx` (§8.3): same chunks payload; adds retrieval score and the source's claim context; focus-trap + focus-restore formalized. | Universal inspector, already wired to evidence chips and deliverable references. |
| `Toaster.jsx` | Kept for stream-level failures only (upload API errors, SSE drops); in-stream errors become `M-08` messages. Toasts never carry actions. | Errors that belong to a message belong in the stream. |
| `workspaceReducer.js` | **Restructured, not rewritten from zero:** `chats[docId]` per-document streams become one `session.messages` array; `delegate` slice becomes plan-card state keyed by message id; `review` slice (events/run/deliverable) becomes run-card state keyed by runId. Hash routing collapses to `#/`. | Keep the tested derivations; drop the mode plumbing. |
| `useEventStream.js` | Kept verbatim (`readSse`). | Proven. |
| `agentLabels.js` | Kept. Reader/Analyst/Writer/Verifier plain-language capability labels. | Trust vocabulary. |

**Routing:** `#/` is the only route for MVP. Deep links to a specific run are replaced by the rail's Runs section + the restore system message (`M-08b`). `parseHash` keeps accepting old hashes (`#/ask`, `#/delegate`, `#/review/:id`) and redirects to `#/` — a stale bookmark must never dead-end.

---

## 3. Backend contract (the spec designs against exactly this)

Verified on `main` (T-01..T-33 merged). These are the only affordances; nothing below invents an endpoint.

### 3.1 REST

| Endpoint | Shape (camelCase wire) |
|---|---|
| `GET /api/docs` | `[{id, name, chunks, uploadedAt}]` (vector-store rows) |
| `POST /api/docs` (multipart `file`) | sync; `200 {id, name, chunks}` · `400 "Only .txt and .md files are supported"` / `"File is empty"` |
| `DELETE /api/docs/{id}` | `204` / `404` |
| `GET /api/docs/{id}/chunks` | `{id, name, chunks:[{index, text}], totalChunks}` |
| `POST /api/chat {sessionId, message, documentIds?}` | SSE: `token {type:"token", text}` · `trace {sources:[{doc, score, text}], retrievalMs, approxTokens, memoryTurns, hasSummary}` · `done {ttftMs, totalMs, promptTokens, completionTokens}` · `error {type:"error", message}` |
| `POST /api/tasks {task, documentIds?}` | `201 {planId, plan:{goal, steps:[{id, agent, title, instruction, dependsOn, inputScope:{documentIds}, tools, retryPolicy}], deliverable}}` · `400/502 {error}` |
| `POST /api/plans/{id}/submit` | `200 {id, status:"awaiting_approval"}` · `409` |
| `POST /api/plans/{id}/approve {approvedBy?}` | `200 {id, status:"approved", approvedBy}` · `409` (validator gate or transition) |
| `POST /api/plans/{id}/discard` | `200 {id, status:"discarded"}` · `409` |
| `POST /api/plans/{id}/runs` | `201 {runId, status:"pending"}` · `409` unless approved |
| `GET /api/runs[?status=]` | `[{id, planId, status, error, startedAt, finishedAt, promptTokens, completionTokens, createdAt, durationMs, estimatedCostUsd}]` |
| `GET /api/runs/{id}` | run fields + `executions:[{id, stepId, agent, instruction, status, attempt, output, startedAt, finishedAt, promptTokens, completionTokens, durationMs}]` |
| `POST /api/runs/{id}/cancel` | `200 {id, status:"cancelled"}` · `409` on terminal/second cancel |
| `GET /api/runs/{id}/deliverable` | `{runId, title, format, content, references:[{n, docId, docName, chunkIndex, citedBy}], verification:{total, verified, unverified, conflicting}}` (404 until completed) |
| `GET /api/runs/{id}/deliverable/download` | `text/markdown` with the references appendix |

**Gaps the spec designs around (endpoints/capabilities that do NOT exist — nothing below may call them):**

| Missing | Consequence in the spec |
|---|---|
| `GET /api/sessions` | no session-list UI (§6) |
| `GET /api/plans/{id}` | re-attached run cards can't resolve per-step doc scope (§7.5) |
| Run-SSE tool-call events | L2 tool detail = execution rows only (§7.5, KI-05/Q-07) |
| Ingestion status stream | `POST /api/docs` is synchronous → two-phase MVP upload status (§7.2) |
| `injectionFindings` in the upload response | scanner runs server-side but the endpoint drops the field (§7.2) |

### 3.2 Run SSE (`GET /api/runs/{id}/events`) — every event the backend emits

Snapshot-then-live: buffered history in sequence order, then a `snapshot.complete {runId, sequence:0}` marker, then live. Bounded buffer (1000), monotonic `sequence`. Envelope: `{runId, sequence, type, payload, timestampUtc}`.

| Event | Payload | Emitted by |
|---|---|---|
| `run.started` | `{planId, goal}` | `RunWorker` on claim |
| `step.started` | `{stepId, agent}` | `StepRunner` per attempt start |
| `step.retrying` | `{stepId, attempt, error}` | `StepRunner` before backoff |
| `step.output` | `{stepId, output}` | `StepRunner` on success |
| `run.progress` | `{completedSteps, totalSteps}` | monotonic, under lock, also in parallel waves |
| `run.failed` | `{error}` | fail-fast after attempts exhausted (or recovery) |
| `run.completed` | `{promptTokens, completionTokens}` | only when the completion CAS wins (T-19 race-safe) |
| `run.cancelled` | — | `POST /api/runs/{id}/cancel`, exactly once (T-19) |
| `deliverable` | `{title, format}` | `IConsolidator` after consolidation |
| `error` | `{message}` | hub failure frame (no runId on it) |

**§7 message-type coverage check:** `M-01` ← user composer; `M-02` ← `POST /api/docs` + `GET /api/docs`; `M-03` ← chat SSE (`token/trace/done/error`); `M-04` ← `POST /api/tasks` + plan submit/approve/discard/runs; `M-05` ← all ten run-stream event types + `GET /api/runs/{id}`; `M-06` ← `deliverable` + deliverable GET/download; `M-07` ← `run.failed` / `run.cancelled`; `M-08` ← client state + `GET /api/runs?status=running`. No event is unmapped.

---

## 4. Information architecture

```
┌────────────────────────────────────────────────────────────────────┐
│ shell top: DocAI · session title · (rail toggle) · motion pref     │  44px
├──────────────┬─────────────────────────────────────────┬───────────┤
│ RAIL 280px   │  CHAT COLUMN  max 760px, centered       │ EVIDENCE  │
│ collapsible  │                                         │ DRAWER    │
│              │  [message stream, scroll]               │ 480px     │
│ Documents    │   M-08 system · M-02 docs · M-01 user   │ overlay   │
│  + upload    │   M-03 answer · M-04 plan · M-05 run    │ (optional)│
│  + status    │   M-06 deliverable · M-07 failure       │           │
│ Runs         │                                         │           │
│  live/recent │  ┌─────────── composer (sticky) ──────┐ │           │
│              │  │ scope summary · [Plan a run] toggle│ │           │
│              │  │ textarea                    [Send] │ │           │
│              │  └────────────────────────────────────┘ │           │
└──────────────┴─────────────────────────────────────────┴───────────┘
```

- **Work pattern:** Operate (composer, inline plan editing, drop targets) + Monitor (live run card). The chat column is the one working field; the rail and drawer support it.
- **Chat column measure:** content column `max-width: 760px` centered in the remaining space; assistant prose renders at `max-width: 66ch`. User messages align to the column's inline-end edge (tinted panel, `M-01`); assistant content is flat on the canvas, no bubble, no card.
- **Rail:** 280px; below 900px it collapses to a toggle in the shell top (off-canvas panel). It never blocks the chat.
- **Evidence drawer:** 480px overlay from the inline-end edge (below 700px: full-width sheet). Opens over the chat; chat stays scrollable underneath.
- **No hash routes for content.** The stream is the history. The only "navigation" is scrolling, the rail, and the drawer.

### 4.1 Rail contents

1. **Documents.** Per-file rows: name, chunk count, status dot + word (`ready`, `processing`, `failed`) — never color alone. Row actions: open evidence (chunks), remove (two-step: press → "Remove {name}?" inline confirm; removal during a run is allowed but the run's frozen doc-set note appears — Q-04 stays open backend-side). Upload button (`+ Add documents`) is the keyboard path for `M-02` (multi-file `<input type="file" accept=".txt,.md" multiple>`).
2. **Runs.** Live and recent runs (from `GET /api/runs`, capped at 8): status dot + elapsed/finished time + first 40 chars of the plan goal. Clicking a live run scrolls the stream to its `M-05` card (re-attaching it if the stream was rehydrated without it, §7.8); clicking a finished run opens its deliverable card context (scroll-to or re-attach of `M-06`).
3. **Footer:** motion preference control (§10.6).

Rail empty states teach: no documents → "Drop .txt or .md files into the chat, or add them here." No runs → nothing (an empty Runs section renders no heading noise).

### 4.2 What the session shows over time

```
[M-08 session start / teach]  ← only when empty
[M-02 documents added: report.md …]
[M-01 user: what does the refund clause say?]
[M-03 assistant answer + evidence chips]
[M-01 user: analyze all of these in parallel]
[M-04 plan-proposal card (editable) → approved]
[M-05 run progress card (live) → completed]
[M-06 deliverable card]
```

---

## 6. Session model — DECISION

**One active session for MVP.** Justification:

- The backend persists conversation memory server-side (`chat_sessions`/`chat_messages`, T-07) keyed by `sessionId`; it has **no endpoint to list sessions**, so a session-list UI would be fake without new backend work.
- The chat IS the product surface (D-20): the user opens one session and works. Multiple concurrent chats are an archival feature, not the core loop.
- `sessionId` is minted once per browser and persisted in `localStorage` (`docai.sessionId`), so the LLM's conversation memory and the server-persisted message history stay coherent across reloads and restarts. Current behavior (a fresh UUID per document selection, in-memory only) is a bug by this model and is corrected in T-34.

**Session-list UI:** deferred until a `GET /api/sessions` endpoint exists (new test case, backend first). When it does, the rail gains a Sessions section above Documents: last 10 sessions, title = first user message (truncated 48 chars), relative timestamp, active dot; "New session" mints a fresh id. Specified now so the backend work is shaped correctly, marked **deferred** so nobody builds UI against an endpoint that does not exist.

**Stream persistence caveat (honest):** client-side stream rehydration from persisted server messages is NOT built in this phase (KI-08). On reload the stream starts empty and a restore system message (`M-08b`) lists in-flight runs (`GET /api/runs?status=running`) and offers re-attachment. Full rehydration is a follow-up test case after this phase.

---

## 7. Message-type inventory

Anatomy template for every type: **regions** (ordered), **states** (the 9-state rule where the component can enter them), **data source** (endpoint/event + fields), **disclosure level mapping**, and a11y notes. Shared contract:

- Every message renders in the stream with a 3-beat entrance (§10.6) only when newly appended (initial batch renders statically; stagger capped at the first 8).
- Timestamps: relative ("2m ago") with absolute on hover/focus (`title`), `tabular-nums`.
- Every message region is a list item in a `<ol aria-label="Conversation">` (semantic order); list-item labels are set from the role ("You said", "DocAI").

### 7.1 M-01 — User text message

- **Anatomy:** tinted panel (accent-soft surface, 4px radius, inline-end aligned, max 66ch) → text (plain text, rendered as text not markdown — the user typed it, it is not a document) → timestamp.
- **Data source:** composer submit (`POST /api/chat` body). Message appended optimistically on submit.
- **States:** idle / (no hover treatment — it is not interactive) / selected (when quoted via "ask about this passage" — Phase 2, do not build) / error never (send failures are `M-08`). Disabled never.
- **Notes:** `Enter` sends, `Shift+Enter` newlines inside the composer (not the message). No markdown rendering of user text (injection-safe by construction; `<` renders literally).

### 7.2 M-02 — Document drop / upload message

The trust surface for ingestion. One message per drop event, containing one row per file.

- **Anatomy:**
  1. Header line: "Added 3 documents" or "Added report.md" (pluralization; names of files with >2 collapse to "+2 more" with full list at L2).
  2. Per-file rows: status dot + status word, file name, meta (size during transfer, chunk count when ready).
  3. Footer (only when any row failed): recovery line — "2 of 3 files failed. Only .txt and .md are supported." — with per-row error text.
- **Per-file pipeline status:** `queued → processing → ready` | `failed`.
  - **Target vocabulary** (what the pipeline actually does): queued → chunking → embedding → ready/failed.
  - **MVP truth:** `POST /api/docs` is synchronous — chunking and embedding complete inside one request; there is no per-phase progress feed. So MVP renders `queued` (files accepted into the batch) → `processing` (request in flight; honest label "chunking and embedding") → `ready`/`failed`. The four-phase states are specified for when ingestion gains a status stream (deferred, backend follow-up); the status *field* is modeled as an enum now so the wire-up is a re-label, not a re-architecture.
- **Data source:** the drop handler (client) for `queued`; `POST /api/docs` per file (sequentially, 1 at a time, respecting backend form-file single-file parsing) for `processing`/`ready`/`failed`; `GET /api/docs` refresh updates rail rows and chunk counts.
- **States:** idle; loading (per-row `processing`, spinner replaces nothing — the row shows a 8px pulse dot + word); error (per-row: red dot + "failed" + error text from the 400 response, e.g. "Only .txt and .md files are supported", "File is empty"); empty (a drop of zero files cannot happen; a cancel/dismiss mid-drop leaves the message un-created); overflow (>6 files: rows collapse behind "Show all N files" disclosure, L2); disabled never.
- **Drop zones + feedback (§8.1 for full interaction spec):** two zones — the whole chat column and the composer. On `dragenter` anywhere over the chat surface: a full-column drop veil (dashed 2px `--line-strong` border, 4% accent wash, centered line "Drop .txt or .md files to add them"). On `dragleave`/drop: veil removed. On drop of a disallowed type: the veil shakes once (100ms translate-x, `prefers-reduced-motion`: opacity flash) and the message records the per-file failure.
- **Notes:** file names wrap (`overflow-wrap: break-word`); long names ellipsize in the middle (`text-overflow: ellipsis` with `direction: rtl` trick or manual middle-truncate) with full name in `title`. Rows are not interactive (no fake affordance); the rail row opens the drawer.
- **Deferred:** injection findings (computed server-side, not exposed by the endpoint). When exposed, an `M-02` footer flag appears: "N flagged patterns in {name} — review before trusting retrieval" with details at L2. Backend follow-up item, logged in §12.

### 7.3 M-03 — Assistant answer with evidence chips

- **Anatomy:**
  1. Prose (markdown, flat on canvas, `66ch` measure, streaming with the caret while tokens arrive).
  2. Evidence chips row: numbered chips `[1] {doc} · chunk` — one per trace source. Chip → opens the Evidence Drawer focused on that chunk (existing `openEvidence` path). Chips are `<button>`s.
  3. Stats line (L0, muted, `tabular-nums`): `retrieval {retrievalMs}ms · first token {ttftMs}ms · {promptTokens} prompt tokens · memory {memoryTurns} turns` — carried verbatim from the current ChatView; it is the cost/latency transparency the trust model needs.
  4. "Retrieved context ({n})" disclosure (L2): full source list with scores + text.
- **Data source:** `POST /api/chat` SSE — `token` (append), `trace` (chips + disclosure), `done` (stats), `error` (→ `M-08` replacement of the streaming placeholder).
- **States:** streaming (caret, composer disabled for send, Stop button available — a Stop control aborts the fetch; the partial answer stays with a "stopped" marker); complete; error (stream dies mid-answer → `M-08` error message replaces the placeholder, partial text preserved); overflow (code blocks/tables scroll horizontally in their own container, `320px` reflow safe); loading (streaming start latency >400ms: three-pulse dot before first token); hover/focus on chips (ring + underline); disabled (chips unclickable while the doc backing them was deleted → chip renders struck-through with `title` "Source document was removed").
- **Trust rules baked in:** if `trace.sources` is empty and the answer contains claims, a "No sources retrieved" marker renders above the answer — unverified by construction (FR-02.5 refusal is server-side; the UI never fabricates confidence).
- **Notes:** streaming uses the existing word-reveal pump (25ms cadence). The announcement behavior is in §9.3.

### 7.4 M-04 — Plan-proposal card (the fast path)

The delegation loop, inline. This is the product's heart; the card is genuinely card-shaped content (discrete, self-contained, scannable).

- **Anatomy:**
  1. Card head: "Proposed plan" + goal line (plan.goal) + plan id (mono, 8 chars).
  2. Step list: one **step card** per plan step — number, title, capability tag (`AGENT_LABELS`: Reader / Analyst / Writer / Verifier), documents line ("documents: all" or named list from `inputScope.documentIds`), dependsOn line ("after step N"), instruction editor.
  3. Actions row: `Approve & run` (primary), `Regenerate`, `Discard`, `Add step`.
  4. Gate state line (replaces/extends the actions row once frozen): "Plan approved and frozen · run {id} started" or "Plan discarded".
- **Editable steps (pre-approval only):** instruction `<textarea>` per step (labeled "Instruction for '{title}'" — visible label pattern of the current DelegateView), move up/down (`<button aria-label="Move '{title}' up">`), delete, add step (appends a retriever-default step chained to the last). Reordering is visual+local; the backend validates the submitted plan, and a failed validator result (409 from approve) surfaces as the card's error state with the message.
- **Approval gate semantics (D-07, backend-enforced — preserved exactly):** `Approve & run` walks `submit → approve → POST /runs` (the existing three-call sequence; 409s from submit/approve are non-fatal, a 409 from runs shows "Approval is pending — {error}"). Once a run request is made the card freezes: editors disabled, "Plan is approved — cancel the run and re-describe the task to change it" notice with the run card link. Approved plans are immutable; edits require cancel-and-duplicate.
- **Regenerate:** re-`POST /api/tasks` with the same brief; the result is a **new** `M-04` card appended below; the old card collapses to `superseded` state (head only + "Plan replaced" note, L2 discloses the old steps read-only).
- **Discard:** `POST /api/plans/{id}/discard` → card enters `discarded` state (frozen, muted); composer refocuses with a hint system message "Describe the task again, or ask another question."
- **Data source:** `POST /api/tasks` (planning), plan record fields (`goal, steps[], inputScope`), the four plan endpoints, `AGENT_LABELS`.
- **States:** planning (skeleton step rows + "Planning…", submit button disabled with label kept); proposed/editable; submitting (buttons disabled, labels kept); approved/frozen; discarded; superseded; error (`POST /api/tasks` 400/502: the message renders in the card's error slot + recovery line "Try rephrasing the task; scope fewer documents"); overflow (>6 steps: list collapses to first 3 + "Show all N steps" disclosure); focus-visible on every control; hover on buttons only.
- **Scope control:** the card shows the run scope as a muted line ("Scope: all documents (N)" or "Scope: {names}") derived from the drop-message state; editing scope post-plan is not allowed (would re-plan — the honest answer is Regenerate with a changed scope). The scope is chosen in the composer (§8.2) before planning.
- **Fast path — "analyze all of these in parallel" (DECISION):**
  - Tier 1 (MVP, no backend change): the composer carries a **`Plan a run` toggle** (a labeled switch, default off) and a client-side **intent suggestion**: when the draft matches delegation phrasing (imperative + collective scope: `analyze|compare|synthesi[sz]e|extract|summarize|draft` + `all|both|these|every|each|documents|in parallel`), a non-blocking suggestion line appears above the submit button: "This sounds like a task to delegate. [Plan this instead]" — pressing it enables the toggle. Enter still sends a plain question (safe default); `Cmd/Ctrl+Enter` submits with the current toggle state.
  - Tier 2 (deferred, Q-06): a server-side router that answers trivial tasks with a direct RAG call instead of a plan. Not specified further.
  - The toggle, when on, renders the submit button as "Plan this" and the resulting message becomes an `M-01` variant with a `task` marker ("You asked DocAI to plan:") followed immediately by the `M-04` card. The full path stays inside the chat: **message → plan card → Approve & run → run card → deliverable card** (§7.5–7.6).
- **Why not automatic:** FR-03.2/Q-06 is open; silently hijacking a question into a plan-and-run (which spends tokens) violates trust. The one-keystroke suggestion honors the owner's "analyze all in parallel" intent without a hidden router.

### 7.5 M-05 — Live run progress card

The Monitor surface inside the stream. Composed from the run SSE; state derives from the proven `deriveTimeline`/`deriveFeed`/`deriveProgress` folds (moved from `workspaceReducer.js`).

- **Anatomy (three levels of the same card):**
  - **L0 — status header (always visible):** status badge (Pending / Running / Completed / Failed / Cancelled — dot + word + aria), progress bar (`role="progressbar"` with `aria-valuemin/max/now`, "Step {n} of {total}"), tokens in/out, elapsed clock (`tabular-nums`, ticks 1s while running), `Cancel run` button (pending/running only).
  - **L1 — step rows + activity feed:** one row per plan step: number, instruction title (40-char clamp), capability tag, live status (`queued/running/done/failed/skipped` — dot + word), attempt marker ("retry · attempt 2"), **elapsed per step** (same ticking clock), **documents this step reads**, token count. Below the rows, the plain-language activity feed (newest at bottom, auto-scroll while running, `deriveFeed` sentences). Rows stream in from `step.started`; the failed row's first error line renders inline next to the status word (the T-29 pattern).
  - **Per-step document resolution (honest limit):** `inputScope` lives on the plan, and the backend exposes no `GET /api/plans/{id}`. In-session runs resolve scope from the `M-04` card's plan state. Re-attached runs (`M-08b`) have no plan in memory and **no endpoint to fetch it**, so their rows render the run's overall scope line only ("documents: all" fallback) with the field modeled and filled the moment a plan-fetch endpoint lands (§12). The retry-backoff countdown ("retrying in {s}s") has the same dependency on the plan's `retryPolicy`; it renders only when the policy is known.
  - **L2 — detail disclosure per step ("Show output"):** 220-char preview at L1 for succeeded steps; full `pre` output on expand; failed steps expose "Show raw output" (the execution row's output IS the error, T-29). A card-level "Full audit" disclosure replays the complete event history (`snapshot`-then-live buffer content, newest-first at L2) with timestamps — the Review Timeline tab's successor. Tool-call drill-down uses `GET /api/runs/{id}` executions (instruction + output per attempt); **honest limit:** the backend does not stream individual tool calls in the run SSE, so L2 tool detail = execution rows + step outputs, refreshed on terminal events (existing `refreshRun` pattern). A live per-tool-call feed would require backend work (KI-05/Q-07); noted in §12.
- **Data source:** `GET /api/runs/{id}` (snapshot restore + refresh on terminal events), `GET /api/runs/{id}/events` SSE (all ten event types, §3.2), `deliverable` event → triggers `M-06` fetch, `run.completed` → refresh + final elapsed, `run.cancelled` → rows settle `skipped`, card enters cancelled (`M-07b` treatment on the same card). `snapshot.complete` is consumed silently (frame boundary, not content).
- **States:** pending (before `run.started`: "Waiting for the worker…" + elapsed since creation); running (live rows, ticking clocks, pulse dot on running steps); retrying (attempt marker + error line + backoff note "retrying in {s}s" — the backoff seconds come from the plan's `retryPolicy`); completed (clocks stop, static, "Report ready" link scrolls to `M-06`); failed (→ `M-07a` treatment, timeline stays auditable); cancelled (→ `M-07b`); stream-lost (SSE error frame or fetch failure → card enters `reconnecting` state: "Live updates lost — reconnecting…" + `Retry now` button re-subscribing; the REST snapshot keeps L0 truthful meanwhile); not-found (404 from the detail fetch → "This run no longer exists" + explanation, the T-29 pattern); overflow (rows scroll inside the card's step region at max-height 60vh; >12 steps impossible — planner bound); focus-visible on all controls; disabled cancel on terminal states with `title` "Only a pending or running run can be cancelled".
- **Cancel:** two-step inline (press "Cancel run" → button swaps to "Confirm cancel?" for 3s → press again confirms). No modal. Justification: cancel is terminal and aborts spend — it deserves a beat, but a modal would be the only modal in the app; the inline swap is lighter and keyboard-equivalent (both presses are Enter/Space).
- **Reload mid-run:** the run card's state derives from snapshot-then-live replay, so a reload loses the card but the rail's Runs section + `M-08b` restore message re-attach it (§7.8). The timeline converges to identical rows regardless of whether the detail fetch or the snapshot lands first (proven property of the current folds; T-34 must keep it).

### 7.6 M-06 — Deliverable card

Arrives as a message when the run completes (triggered by the `deliverable` event or `run.completed` → deliverable fetch).

- **Anatomy:**
  1. Head: title (deliverable.title) + provenance line (L0): `plan {id8} · run {id8} · {docCount} documents sourced`.
  2. Verification legend + summary chips (structured): `✓ Verified {n} · ○ Unverified {n} · ⚡ Conflicting {n}` — from `verification {total, verified, unverified, conflicting}`. Legend semantics fixed: Verified = citation resolved to a resolvable chunk; Unverified = no resolvable citation (with reason at L2); Conflicting = two sources quoted side-by-side. These are deterministic checks (T-21), never agent opinion.
  3. Evidence chips row: one per reference `[n] {docName} · chunk {i}` → Evidence Drawer by chunk index (existing `openChunkByIndex`).
  4. Report body: markdown rendered with the inline `(unverified)`/`(conflicting)` annotations upgraded to the same badge styles (existing `annotateLabels` + custom `code` renderer — carried over).
  5. Actions: `Export markdown` (the download endpoint, `<a download>`), `Copy markdown` (clipboard with fallback toast).
- **Data source:** `GET /api/runs/{id}/deliverable` (+ `deliverable` SSE event `{title, format}`), `GET /api/runs/{id}/deliverable/download` for export.
- **States:** loading (event arrived, fetch in flight: skeleton header line "Consolidating report…"); ready; failed/no-deliverable (run failed or cancelled → no deliverable: the `M-05` card carries the terminal state instead, and no `M-06` is appended — a run that never completed never fakes a report); copy-error (clipboard blocked → toast naming the fallback); overflow (long report: the body renders in full in the stream — the report is the message; no internal scroll well. Export is the way to take it elsewhere).
- **Trust rules baked in:** the legend is never decorative — chips always show real counts; conflicts are quoted inline by the report body, never summarized away; a claim with no citation renders its Unverified badge. If `verification` is missing from the payload (older record), the chips row renders "Verification data unavailable for this report" rather than zeros that look like "nothing to verify".

### 7.7 M-07 — Failure and cancel states (inline, recoverable)

Two treatments on the `M-05` card itself (they are run states, not separate messages), plus one standalone:

- **M-07a run.failed:** the card's L0 badge → Failed (red dot + word); a failure block renders below the header: bold "Run failed", the error (`run.error` from the refreshed detail, which is `StepRunner`'s last error), "Failing step: step {n} ({stepId})" when the fold identifies it. Recovery actions: `Retry as new plan` (pre-fills the composer with the original task text, `Plan a run` toggle on, focus in composer — a re-plan is a new `M-04`; the backend has no run-retry endpoint) and `Open full audit` (L2 disclosure). The timeline stays fully auditable (never hidden).
- **M-07b run.cancelled:** badge → Cancelled; line "Run cancelled — queued steps were skipped" (the T-19 semantics stated in product language). Recovery: same `Retry as new plan`. Rows show `skipped` status with the muted dot.
- **M-07c stream-lost (standalone):** `M-08` variant when the run SSE dies irrecoverably: "Live updates for run {id8} stopped." + `Reattach` button.
- Announcement: run.failed uses the assertive live region once (§9.3); cancel uses polite.

### 7.8 M-08 — System / error messages

Small, flat, muted, never a card. Variants:

- **M-08a teach (session start):** only when the session has no messages and no documents: two short lines + the drop affordance baked in ("Drop .txt or .md files into this chat to get started, or add documents from the rail. Then ask a question, or turn a task into a plan."). Not a marketing hero — a 2-line instruction block at the top of the empty stream.
- **M-08b restore:** on load with in-flight runs (`GET /api/runs?status=running`): "You have a run in progress from a previous visit." + one button per run `Reattach run {id8}` → appends a fresh `M-05` card at the stream end and subscribes.
- **M-08c error:** API/SSE failures that belong to the conversation: message text (the error, verbatim when available) + recovery line. For chat send failures: "DocAI could not answer — {message}. Your message is kept below; try again." (the failed `M-01` stays, a `Try again` button re-sends the same body).
- **M-08d note:** low-stakes confirmations that are part of the conversation (e.g. "Plan discarded. Describe the task again, or ask a question."). These are `role="status"` polite.
- **Data source:** client state, fetch errors, SSE `error` frames (both streams). Rules: never blame the user; never "Error" alone; every variant names the next action; toasts (Toaster) are reserved for context-free failures (clipboard, rail fetches) and never duplicate an in-stream message.

---

## 8. Interaction spec

### 8.1 Drag & drop

| Aspect | Spec |
|---|---|
| Zones | Chat column (whole scroll area) + composer. The rail is NOT a drop zone (its upload button is the keyboard/precision path). |
| Enter feedback | `dragenter` on the column: column gains `.drop-veil` (dashed 2px `--line-strong`, accent wash at 4% alpha, one line of copy). The veil is `aria-hidden` — the equivalent keyboard path is the rail's Add documents button. |
| Invalid file | Per-file failure row in `M-02` ("Only .txt and .md files are supported"). The veil never swallows the failure. |
| Multi-file | All files → one `M-02` message; uploads run sequentially (backend parses one form file per request); rows update independently; a failure does not abort the batch. |
| Paste | `paste` with files in the composer creates the same `M-02` (parity for keyboard-adjacent flow). |
| During a run | Allowed. The run operates on its frozen doc-set snapshot (plan-time `inputScope`); the `M-02` footer adds "Documents added now won't join running plans." (Q-04 deletion-mid-run behavior stays an open backend question; the UI states the safe truth). |
| Touch | `pointer: coarse` devices get no drag illusion; the composer upload affordance is the documented path (never gate a feature behind hover/drag). |

### 8.2 Composer

- **Anatomy:** row 1: scope summary (button "Scope: all documents (N)" → popover with checkbox list of docs + "All documents"; native checkboxes; `role="dialog"`-free — a small popover panel with Escape-to-close and focus return). Row 2: `Plan a run` toggle (labeled switch, `aria-pressed` on a button, not a checkbox — it changes submit semantics). Row 3: textarea (label "Message" — visually a persistent mini-label, never placeholder-only; placeholder shows an example: "Ask about the documents, or describe a task…") + `Send` / `Plan this` button.
- **Keyboard:** `Enter` send (question), `Cmd/Ctrl+Enter` send respecting the toggle, `Shift+Enter` newline. Tab order: scope → toggle → textarea → submit.
- **States:** empty (textarea focused on session start, autofocus after the teach message); streaming (`Send` disabled with spinner + label kept, `Stop` appears beside it); busy-uploading (both submit paths disabled, label kept); error (never disabled-until-valid: an empty submit focuses the textarea and announces "Type a message first" via the polite region); overflow (textarea grows to max 6 rows then scrolls).
- **16px rule:** textarea font-size ≥16px below 640px viewports (iOS zoom).
- **44px targets:** scope, toggle, and submit are ≥44px hit areas (40px visual where density demands, expanded by pseudo-element).

### 8.3 Evidence drawer

- Adapted `ChunkDrawer`: `role="dialog"` `aria-modal="true"`, `aria-labelledby` the document name heading, focus moved in on open (to the drawer's close button... no — to the heading region's first focusable = close button is standard; **decision:** focus the focused chunk element if one exists via `tabindex="-1"`, else the close button), `inert` on the chat container behind, Escape closes, focus returns to the triggering chip (the existing trigger ref pattern must be formalized — T-36).
- Contents: document name, chunk count, chunks with `chunk-index` anchors; focused chunk highlighted (2px `--accent` inset ring + scroll-into-view); each chunk shows text in mono, index, and (when opened from `M-03`) the retrieval score of the originating source.
- Overlay: click-backdrop closes; `overscroll-behavior: contain`; width 480px (full-width sheet <700px).
- Kept from T-25: evidence sources carry the chunk text verbatim → exact-match focus resolution; deliverable references carry the index directly.

### 8.4 Keyboard path — the full flow, walked

| Step | Keyboard action |
|---|---|
| Add documents | Tab to rail → `+ Add documents` (opens file picker, multi-select, Enter) → uploads run; or paste files into composer |
| Ask | Tab to composer textarea → type → `Enter` |
| Watch answer | (no keys needed; polite announcements §9.3) → `Tab` to an evidence chip → `Enter` opens drawer focused on the chunk → `Escape` returns focus to the chip |
| Delegate | Toggle `Plan a run` (`Space` on the switch) → type task → `Cmd/Ctrl+Enter` (or the intent suggestion's `Plan this instead` button) → plan card renders |
| Edit plan | Tab through step cards: instruction textareas (direct typing), move/delete buttons, `Add step`; `Approve & run` via `Enter` |
| Watch run | (announcements) → `Cancel run` if needed: `Enter`, `Enter` again to confirm |
| Deliverable | Tab to evidence chips → drawer; `Export markdown` (`Enter` triggers download); `Copy markdown` |
| Escape discipline | Escape unwinds newest-first: drawer → (no other layers in MVP) |

Focus order follows DOM order = visual order (rail → chat column top-to-bottom → composer). Skip link: "Skip to composer" as the first focusable element.

### 8.5 Live-region announcements (a11y)

- One stable polite region (`role="status"`, `aria-live="polite"`, visually hidden, present in DOM from mount) + one assertive region (`role="alert"`) for run.failed and unrecoverable stream loss only.
- Announcements (short, self-standing, throttled ≥1 per 2s, latest-wins):
  - upload: "{n} documents added" / "{name} failed: {reason}"
  - answer streaming: "DocAI is answering" (once), completion silent (the text is the content)
  - plan: "Plan ready: {n} steps" · "Run started" · "Run completed, report ready" · "Plan approved"
  - run: "Step {n} of {total} started: {title clamp 40}" · "Step {n} retrying (attempt {m})" · "Run failed: {error first line}" (assertive) · "Run cancelled"
- Progress bar carries its own `aria-label` ("Run progress: 2 of 5 steps completed") updated on each `run.progress` — the bar is the region for quantitative state.
- The activity feed is NOT itself a live region (it would re-read everything); the summary region carries the narrative.

### 8.6 Empty states that teach

- Empty session, no docs: `M-08a` teach block + composer focused.
- Docs, no messages: composer focused; rail is full; no empty-stream text beyond the teach line "Ask a question to start." (one line).
- No runs (rail): the section renders nothing (not "No tasks yet" noise).
- Deliverable tab of a failed run: never renders — the failed `M-05` card is the truth.

---

## 9. Accessibility floor (the eight, enforced)

1. Everything operable says what it is: every control is `<button>`/`<a>`/`<input>`/`<textarea>` with a visible or `aria-label`ed name; status dots are `aria-hidden` with the word beside them.
2. No Tab stop without a visible landing: `:focus-visible` ring 2px `--focus-ring`, offset 2px, on every interactive element; never `outline: none` without the replacement ring.
3. Keyboard completes every flow (§8.4 walked).
4. Motion respects `prefers-reduced-motion` AND an in-UI three-level preference (§10.6); nothing moves >5s without a pause control (the only self-moving things: pulse dots ≤1.2s loop, progress bar width).
5. 200% zoom and 320px reflow: no fixed heights on text containers; the rail collapses; step rows wrap; the drawer becomes a full-width sheet; the composer stays reachable.
6. Contrast: every pair measured — state colors render as dark-text-on-tint (never white-on-fill, which the baseline audit measured failing at 3.19–3.30:1); muted text ≥4.5:1 against its actual background (baseline `--mut` #6b7280 on card measured 4.40:1 — replaced, not tweaked).
7. Color never alone: every state = dot glyph + word; Verified/Unverified/Conflicting badges carry glyph + label; the progress bar carries aria-valuenow + text.
8. Placeholders never labels: composer, instruction editors, and file input all carry real labels.

---

## 10. Visual system — tokens (CSS custom properties)

> **SUPERSEDED (2026-12-23, D-21, user direction):** the design values in this section are replaced by `frontend/design.md` as the source of design truth (Databricks-red primary, navy/ink darks, DM Sans + DM Mono, square controls). The structure of this section (token roles, badge rule, motion gating, accessibility floor) still applies; T-34's `styles.css` implements `design.md`'s values under the same token names. The original ledger-green tables are kept below for history.

Product register → **Whisper** commitment: neutrals carry the surface; one hue does the work. All values OKLCH, three decimals for L/C, no pure black/white/gray.

### 10.1 Color — hue decision

**Hue 155, "ledger green."** Reason tied to this product, not the category: DocAI's promise is verified, auditable findings — the archival ledger, not the AI demo. The hue is therefore shared by the primary action and the Verified semantic; state roles (unverified amber, conflict/failure red) stay distinct, and every state carries glyph + word so deutan/protan users are never hue-dependent. Neutrals are tinted toward the same hue at ≤0.01 chroma so surfaces feel related. This replaces the audited `--acc:#4f46e5` (indigo, the generic tech hue — flagged by the design check) without swapping it for the nearest reflex.

| Token | Light | Dark | Role |
|---|---|---|---|
| `--canvas` | `oklch(0.975 0.005 155)` | `oklch(0.17 0.008 155)` | page background |
| `--surface` | `oklch(0.995 0.003 155)` | `oklch(0.215 0.010 155)` | raised: cards, plan/run/deliverable, composer field |
| `--surface-tint` | `oklch(0.945 0.015 155)` | `oklch(0.26 0.018 155)` | user message panel, activity feed, chip bg |
| `--ink` | `oklch(0.27 0.018 155)` | `oklch(0.93 0.010 155)` | body text (≥12:1 on canvas) |
| `--ink-2` | `oklch(0.42 0.018 155)` | `oklch(0.80 0.012 155)` | secondary text, step titles |
| `--ink-3` | `oklch(0.51 0.020 155)` | `oklch(0.68 0.015 155)` | muted meta, stats lines (≥4.5:1 on `--surface`) |
| `--line` | `oklch(0.90 0.008 155)` | `oklch(0.31 0.015 155)` | borders, dividers |
| `--line-strong` | `oklch(0.82 0.015 155)` | `oklch(0.40 0.020 155)` | drop veil, focused chunk ring |
| `--accent` | `oklch(0.45 0.085 155)` | `oklch(0.75 0.100 155)` | primary action, focus ring, active states |
| `--accent-ink` | `oklch(0.985 0.008 155)` | `oklch(0.20 0.030 155)` | text on accent fills |
| `--accent-soft` | `oklch(0.94 0.030 155)` | `oklch(0.30 0.045 155)` | selected/active tint bg, user message panel |
| `--ok` | `oklch(0.42 0.100 152)` | `oklch(0.80 0.100 152)` | verified / succeeded — **as text or tint, not white-on-fill** |
| `--ok-bg` | `oklch(0.955 0.035 152)` | `oklch(0.28 0.040 152)` | verified badge bg |
| `--warn` | `oklch(0.44 0.110 70)` | `oklch(0.82 0.100 80)` | unverified / running / retrying |
| `--warn-bg` | `oklch(0.960 0.045 85)` | `oklch(0.30 0.045 80)` | warn badge bg |
| `--danger` | `oklch(0.50 0.150 25)` | `oklch(0.72 0.120 25)` | conflicting / failed / cancel |
| `--danger-bg` | `oklch(0.960 0.025 25)` | `oklch(0.28 0.040 25)` | danger badge bg |
| `--focus-ring` | `var(--accent)` | `var(--accent)` | `:focus-visible` outline color |

**Badge rule (fixes the 9 measured FAILs):** state badges are `tinted bg + dark state text` (`--{state}` on `--{state}-bg`, each pair ≥4.5:1). White-on-fill badges are banned at any state color. The Verified badge may use the filled form only at the dark fill `oklch(0.42 0.100 152)` with `--accent-ink` text (≈5.5:1); default is the tinted form.

Dark mode is authored independently (surface lightness carries depth; accents lose chroma near the extremes; every pair re-checked) — not an inversion. `prefers-color-scheme` sets the default; a `data-theme` override is a Phase-2 control (not built now).

### 10.2 Type

One family, product register — **`--font-ui: system-ui, -apple-system, "Segoe UI", Roboto, sans-serif`** (deliberate: zero-dep frontend, system stack is legitimate for product; a costume webfont would be the reflex). Mono for machine values and chunk text: **`--font-mono: ui-monospace, "SF Mono", "Cascadia Mono", Menlo, Consolas, monospace`**.

| Token | Value | Role |
|---|---|---|
| `--text-body` | `15px / 1.6` | chat prose, report body (measure ≤66ch) |
| `--text-meta` | `12.5px / 1.4, weight 500` | stats lines, step meta, timestamps (`font-variant-numeric: tabular-nums`) |
| `--text-label` | `11px / 1.3, weight 600, letter-spacing 0.02em` | micro labels (status words, capability tags) — used sparingly, no uppercase eyebrow pattern |
| `--text-title` | `16px / 1.35, weight 600` | card heads (plan, run, deliverable), composer label |
| `--text-stream-title` | `21px / 1.3, weight 600` | deliverable title (the largest type in the stream) |
| `--font-mono-size` | `13px / 1.55` | chunk text, raw output, ids |

Hierarchy rule of 3 per block: hook (card title, 16) / bridge (goal or provenance line, meta) / detail (body 15 or meta 12.5). Between adjacent visible levels the ratio is ≥1.3 (16→21, 15→21 for the stream's largest jump); within dense meta rows weight and color carry hierarchy (surface.md's compressed-scale allowance). **Weights used: 400 (body), 500 (meta), 600 (titles/labels); nothing lighter than 400 anywhere.** `font-variant-numeric: tabular-nums` on every counter, clock, and stat. `text-wrap: balance` on card titles; `overflow-wrap: break-word` on file names, chunk text, and raw output.

### 10.3 Spacing — the 1-4-9 rhythm

Every spacing value is a multiple of 1, 4, or 9 units (unit = 4px). No in-betweens.

| Token | Value | Role |
|---|---|---|
| `--sp-1` | `4px` | icon/text inline gap, chip internal vertical |
| `--sp-2` | `8px` | chip padding, list row internal, button gap |
| `--sp-3` | `12px` | message vertical rhythm, card row gap |
| `--sp-4` | `16px` | card padding, composer padding, section gap within a card |
| `--sp-6` | `24px` | stream column padding, card stack gap |
| `--sp-9` | `36px` | between major message groups (plan→run→deliverable get no extra — they are one conversation beat; 36 is for stream top/bottom) |
| `--sp-18` | `72px` | teach-block inset from stream top |

### 10.4 Radius and elevation (role-based, not global)

| Token | Value | Role |
|---|---|---|
| `--r-ctl` | `4px` | buttons, chips, badges, inputs — squared, **no pills** (13 pill-radius selectors in the baseline are replaced) |
| `--r-panel` | `8px` | step cards, drawer, composer field, activity feed |
| `--r-card` | `12px` | plan/run/deliverable card outer |
| `--shadow-drawer` | `0 0 0 1px var(--line), -8px 0 24px oklch(0.2 0.02 155 / 0.12)` | drawer only |
| — | none elsewhere | cards separate by border + surface, not shadow; the theatrical `0 25px 50px` class of shadow is banned |

### 10.5 Iconography

One inline SVG set (single stroke weight, 16px grid, `aria-hidden="true"` + text label beside, or `aria-label` when icon-only): plus, upload, close, chevron up/down, external/export, copy, warning triangle, check, dot (rendered, not icon), clock. No emoji anywhere (the rail's `📚 🗂 📦` and the `⚠️` error prefix in current code are removed; errors get the warning glyph + text).

### 10.6 Motion

Opt-in: the static version is the default; motion is applied inside `@media (prefers-reduced-motion: no-preference)` and behind a `data-motion` root attribute driving a three-level preference (rail footer: "Motion: off / reduced / standard", persisted `localStorage`).

| Token | Value | Role |
|---|---|---|
| `--dur-instant` | `80ms` | press feedback |
| `--dur-fast` | `150ms` | hover, focus ring, chip states |
| `--dur-move` | `250ms` | drawer open/close, popover, card entrance settle |
| `--dur-settle` | `400ms` | run card state transitions, deliverable arrival |
| `--ease-out` | `cubic-bezier(0.2, 0, 0, 1)` | sharp deceleration (no bounce/elastic) |
| `--ease-inout` | `cubic-bezier(0.4, 0, 0.2, 1)` | drawer travel |
| `--stagger` | `20ms` | cascade delay unit, `±5ms` jitter, first 8 messages only |

**Three-beat entrance** (new message; keyframes `msg-in`): beat 1 at 0ms `scale(0.95) opacity 0`; beat 2 at 150ms `scale(1.02) opacity 0.8`; beat 3 at 250ms `scale(1) opacity 1`. `transform` + `opacity` only. Exits (drawer close) run ~70% of entrance (~175ms). Reduced: opacity-only 100ms crossfade. Off: none (state changes render instantly).

Live-state motion (functional, not decorative): running-step pulse dot (opacity 1→0.45→1, 1.2s loop — survives reduced-motion as an allowed progress indicator, paired with the word "running"); progress bar width transition `--dur-settle`; ticking clocks (text, no motion). Cancel-confirmation swap: 80ms opacity crossfade. No scroll-jacking; stream auto-scroll while streaming is a scroll, not an animation.

---

## 11. Progressive disclosure mapping (L0 / L1 / L2)

| Message type | L0 status (always) | L1 narrative (one level) | L2 evidence (two levels) |
|---|---|---|---|
| M-02 documents | per-file status dot + word, chunk counts | failure reasons per row | full file list when collapsed; (deferred: injection findings) |
| M-03 answer | stats line (latency, tokens, memory) | the prose itself | evidence chips → drawer; retrieved-context disclosure with scores |
| M-04 plan | gate state line (proposed/approved/discarded) | step cards: title, capability, documents, deps | instruction editors pre-approval; superseded plan's full steps |
| M-05 run | badge, progress bar, tokens, elapsed, cancel | step rows (status/retry/doc/elapsed) + activity feed | per-step output preview→full; full audit replay; execution detail from `GET /api/runs/{id}` |
| M-06 deliverable | verification counts, provenance | the report body | evidence chips → drawer; references with `citedBy` |
| M-07 | terminal badge | error/first-line reason + recovery action | raw step output; audit replay |
| M-08 | the message itself | recovery line | — |

Rules carried from the trust model: every claim has a badge + ≥1 evidence chip or is explicitly Unverified; conflicts surface, never bury; approved plan versions display their frozen state; Review never rewrites history (the audit replay is append-only truth from the event log).

---

## 12. Deferred / follow-up ledger (not silently dropped)

| Item | Why deferred | Re-entry |
|---|---|---|
| `GET /api/sessions` + session-list rail section | no endpoint; MVP is one session (§6) | backend test case, then rail section |
| `GET /api/plans/{id}` | no endpoint; per-step scope on re-attached run cards falls back to "documents: all" (§7.5) | small backend test case, then the run card fills the field |
| Full chat rehydration from persisted server messages | KI-08; stream restore via `M-08b` covers runs | follow-up test case after T-37 |
| Four-phase upload statuses (chunking/embedding split) | `POST /api/docs` is synchronous | ingestion status stream (backend) |
| Injection findings in `M-02` | scanner runs but endpoint doesn't expose `InjectionFindings` | small backend test case: add `injectionFindings` to the 200 body |
| Live per-tool-call progress in `M-05` | run SSE carries step lifecycle, not tool calls (KI-05/Q-07) | `tool_calls` persistence decision |
| Server-side task router (Tier 2 fast path) | Q-06 open | decision, then planner work |
| `data-theme` manual dark-mode toggle | `prefers-color-scheme` default is enough for MVP | Phase-2 control |
| Plan editing beyond instruction/reorder/add/delete (e.g. scope-per-step editing UI) | current T-26 capability set preserved; more invites re-plan ambiguity | product decision |
| Stop mid-stream token reveal | current send path has no abort; **M-03 specifies a Stop button** — this is IN scope for T-34 (abort fetch, keep partial), listed here only to note the backend keeps no partial memory server-side | — |

---

## 13. Baseline audit (design check, run 2026-12-23)

`node <skill>/scripts/check.mjs .` on the current frontend: **9 FAIL / 20 WARN across 2 files.**

- **FAIL (contrast):** `.task-chip`, `.delegate-scope-chip/.delegate-example-chip`, `.filter-chip`, `.ref-chip` (4.40:1 — `--mut #6b7280` on `--card #f4f4f5`); `.monitor-badge.ok`, `.v-chip.ok` (3.30:1 — white on `--ok #16a34a`); `.monitor-badge.warn`, `.v-chip.warn`, `.v-inline.warn` (3.19:1 — white on `--warn #d97706`).
- **WARN (reflex):** `--acc #4f46e5` indigo token + 10 indigo usages (the generic tech hue); pill radius on 13 selectors.
- **WARN (contrast, text-on-page):** `.delegate-notice`, `.monitor-attempt`, `.monitor-status.*`, `.monitor-feed-line.*`, `.delegate-frozen` (state colors as text at 3.19–3.30:1 against card/page).
- **Not measured:** 9 `.jsx` component files carry no inline styles, so the script's stylesheet pass covers the full visual surface.

Disposition: the T-37 token pass replaces every flagged value — tinted badges and darkened state-text pairs per §10.1, `--r-ctl` 4px replacing pills, hue 155 replacing indigo. These are acceptance criteria for T-37 (§14.4), and T-37 re-runs the check to zero FAILs with each remaining WARN nameable.

---

## 14. Build plan for implementation agents (test-first, D-10 style)

One test case = one worktree branch = one PR titled exactly `T-xx <title>`; red→green; fixes as `T-xx-fix`. Branch prefix `cc/t-3x-*`. Every case keeps the suite green (`dotnet test` untouched by frontend cases; `npm run build` + frontend behavior tests via Vitest/RTL or the repo's existing frontend test convention — T-24..T-29 precedent applies) and preserves D-07 approval-gate semantics and the D-19 cancel semantics in every code path.

### T-34 — Chat-first shell, stream, composer, and document messages

- **Scope:** replace `WorkspaceShell` mode IA with the single-route chat surface (`#/`); one `session.messages` stream; `M-01`, `M-02`, `M-03`, `M-08a/b/c/d`; rail (Documents + Runs sections, status dots); drop zones + composer (§8.1–8.2); sessionId persisted in `localStorage`; legacy hash redirect; Stop button on streaming.
- **Files:** `frontend/src/components/ChatWorkspace.jsx` (new), `DocumentMessage.jsx` (new), `AnswerMessage.jsx` (new, absorbs ChatView's rendering), `Composer.jsx` (new), `LeftRail.jsx` (rewrite), `ChunkDrawer.jsx` → `EvidenceDrawer.jsx` (rename/adapt), `state/workspaceReducer.js` (restructure), `state/useWorkspace.js` (session model, upload batch, drop handlers), `styles.css` (tokens §10 land here as custom properties; old mode classes removed), `App.jsx`, delete `ChatView.jsx`, `DelegateView.jsx`, `ReviewView.jsx`, `WorkspaceShell.jsx`.
- **Acceptance:**
  1. Dropping 3 files (one invalid) yields one `M-02` with per-row `queued → processing → ready/failed` and the exact backend error strings; rail reflects chunk counts after `GET /api/docs`.
  2. Session id survives reload (localStorage) and the same `sessionId` reaches `POST /api/chat`; conversation memory continuity verified against the server-side store.
  3. Full keyboard walk (§8.4 steps 1–2) passes; `:focus-visible` on every control; drop veil is `aria-hidden` and the rail button is the keyboard path.
  4. Legacy `#/delegate`, `#/review/:id` hashes redirect to `#/` without a dead end.
  5. Stop aborts the chat fetch and keeps the partial answer with a "stopped" marker.

### T-35 — Plan-proposal card and the fast path

- **Scope:** `M-04` with the full approval-gate walk (submit/approve/run), editable step cards (instruction, move, add, delete), regenerate→supersede, discard, frozen guard, error states, `Plan a run` toggle + intent suggestion (Tier 1), scope summary in composer.
- **Files:** `PlanMessage.jsx` (new), `Composer.jsx` (toggle + suggestion), `workspaceReducer.js` (plan slice keyed by message id), `useWorkspace.js` (plan calls moved from the delegate slice; three-call approve walk preserved), `agentLabels.js` (reused).
- **Acceptance:**
  1. "analyze all of these in parallel" (toggle on or suggestion accepted) → `POST /api/tasks` → editable card → `Approve & run` → run created; the user never left `#/`.
  2. Approval gate: 409 from runs before approval renders "Approval is pending — {error}"; post-approval edits are impossible (frozen guard matches T-29 behavior); discard → `discarded` state + composer refocus.
  3. Regenerate appends a new card and the old one renders `superseded` (read-only at L2).
  4. Planner failure (400/502) renders the card's error state with recovery line; no silent swallow.
  5. Keyboard: every step-card control reachable and operable; labels are visible, not placeholders.

### T-36 — Live run progress card and failure/cancel states

- **Scope:** `M-05` (L0 header + progressbar, L1 step rows with per-step elapsed/retry/documents + activity feed, L2 output/audit disclosures), cancel two-step, `M-07a/b/c`, `reconnecting` + not-found states, `M-08b` reattachment, rail Runs wiring; move `deriveTimeline`/`deriveFeed`/`deriveProgress` into the run-card module.
- **Files:** `RunMessage.jsx` (new), `EvidenceDrawer.jsx` (focus-trap/restore formalized), `workspaceReducer.js` (run slice keyed by runId; `run.cancelled` handling added — today's reducer ignores it), `useWorkspace.js` (`monitorRun`, cancel confirm, reattach).
- **Acceptance:**
  1. All ten run-SSE event types are consumed correctly; a snapshot-then-live reload mid-run converges to identical rows (the proven fold property, kept).
  2. `run.cancelled` settles rows to `skipped`, badge to Cancelled, exactly once (D-19 semantics visible in UI); `run.failed` renders the failing step + reason and keeps the timeline auditable.
  3. Per-step elapsed clocks tick only while running; step rows show documents per `inputScope` (names resolved, "all" fallback).
  4. Cancel: two-step inline confirm; second-cancel 409 surfaces "Only a pending or running run can be cancelled" without breaking the card.
  5. Announcements: polite region announces step starts/retries/completion; run.failed hits the assertive region once; progressbar `aria-valuenow` tracks `run.progress`.

### T-37 — Deliverable card, token system, and the accessibility floor

- **Scope:** `M-06` (legend + chips + annotated markdown + export/copy); wire the full §10 token system replacing every legacy value; remove emoji/pill/indigo remnants; motion preference control + three-beat entrance + reduced-motion behavior; skip link; 200% zoom + 320px reflow sweep.
- **Files:** `DeliverableMessage.jsx` (new), `styles.css` (token values + component re-skin), `LeftRail.jsx` (motion pref control), `ChatWorkspace.jsx` (skip link, live regions, `data-motion` root attr), `index.html` (`lang`, title).
- **Acceptance:**
  1. Completed run → deliverable card with structured verification counts (not zeros when absent), evidence chips opening the drawer by chunk index, export via the download endpoint, copy with fallback toast.
  2. `node <skill>/scripts/check.mjs .` reports **0 FAIL**; every remaining WARN has a named decision (e.g. "running pulse dot is a progress indicator, allowed").
  3. `prefers-reduced-motion: reduce` + each `data-motion` level verified: entrances become 100ms crossfades (reduced) or instant (off); pulse dot survives as the allowed progress indicator.
  4. Keyboard walk §8.4 end-to-end passes including drawer trap/restore and Escape discipline.
  5. 320px and 200% zoom: rail collapses, drawer full-width sheet, no horizontal scroll anywhere, no clipped text containers.

**Ordering:** T-34 → T-35 → T-36 → T-37 (each builds on the previous slice; T-35 and T-36 touch disjoint message types but share the reducer restructure from T-34).

---

## 15. Squint test / smell test summary

Squint (what are the 3 most important things?): the composer (operate), the newest live card (monitor), the verification legend (trust). Everything else is quiet. Stranger test: a warm-paper neutral surface with one ledger-green accent, squared controls, a mono evidence layer, and a live progress card — the palette reads "verified archive," not "AI demo"; no gradient, no glass, no pill, no emoji, no fade-up carpet. If a reviewer can still say "AI made that," the reflex to remove is the nearest one in §13, not a new coat of paint.
