// Workspace state machine — T-34 chat-first restructure (D-20).
// One route (#/), one session message stream. The T-24 mode plumbing is gone;
// parseHash still accepts legacy hashes (#/ask, #/delegate, #/review/:id) so a
// stale bookmark redirects to #/ instead of dead-ending.
// The T-26 delegate slice and the T-27/T-28/T-29 review slice (plus the pure
// deriveTimeline / deriveFeed / deriveProgress folds) are kept verbatim: T-35
// and T-36 rebuild the plan/run cards on top of them and their tested state
// transitions must not be deleted prematurely (spec §14 ordering note).

// Legacy mode routes all resolve to the single chat route.
export function parseHash(hash) {
  const path = hash.replace(/^#\/?/, "");
  if (path === "" || path === "chat") return { mode: "chat", legacy: false };
  return { mode: "chat", legacy: true };
}

// Session id: minted once per browser and persisted, so the server-side
// conversation memory (chat_sessions/chat_messages, T-07) stays coherent
// across reloads and restarts (spec §6 — the per-document fresh UUID was a
// bug by that model).
const SESSION_KEY = "docai.sessionId";

export function readSessionId() {
  try {
    return localStorage.getItem(SESSION_KEY);
  } catch {
    return null;
  }
}

export function writeSessionId(sessionId) {
  try {
    localStorage.setItem(SESSION_KEY, sessionId);
  } catch {
    // Non-durable session id is acceptable.
  }
}

export function readRailOpen() {
  try {
    const stored = localStorage.getItem("docai.railOpen");
    return stored === null ? true : stored === "1";
  } catch {
    return true;
  }
}

export function writeRailOpen(open) {
  try {
    localStorage.setItem("docai.railOpen", open ? "1" : "0");
  } catch {
    // Non-durable rail state is acceptable; never fail on storage errors.
  }
}

// Message kinds (spec §7):
//   user      M-01 text (plain, never markdown)
//   docs      M-02 upload batch, one row per file
//   assistant M-03 streaming answer (content/trace/stats), "stopped" marker
//   system    M-08a teach | M-08b restore | M-08c error (+ Try again) | M-08d note
//   plan      M-04 plan-proposal card (T-35; state lives in plans[msgId])
//   run       "Run started" placeholder line (T-35); T-36 replaces its render
//             with the live M-05 card (carries { runId, planId, planMsgId, goal })
export const initialWorkspaceState = {
  docs: [],            // [{ id, name, chunks, uploadedAt }] — live from GET /api/docs
  sessionId: null,     // persisted localStorage id (set in initWorkspaceState)
  messages: [],        // the one session stream, in conversation order
  busy: false,         // a chat response is streaming/revealing
  uploading: false,    // a document upload batch is in flight
  planning: false,     // a plan creation is in flight (T-35 fast path)
  input: "",           // composer value
  planToggle: false,   // "Plan a run" switch (T-34 renders it; T-35 wires the plan path)
  scope: { mode: "all", ids: [] }, // chat retrieval scope ([] = all documents)
  sessions: [],        // [{ id, summary, createdAt }] from GET /api/sessions
  runs: [],            // rail Runs section, capped at 8 (GET /api/runs)
  lastFailedSend: null,// { message, documentIds } — powers the M-08c Try again
  announce: null,      // polite live-region text, latest-wins
  alert: null,         // assertive live-region text (run-level failures, T-36)
  railOpen: true,      // restored from localStorage in initWorkspaceState
  drawer: null,        // evidence drawer payload
  toasts: [],          // [{ id, message }] — stream-level failures only
  delegate: {          // T-26 slice kept for T-35 (plan-proposal card rebuild)
    taskText: "",
    scope: [],         // selected documentIds; [] = all documents
    planId: null,
    plan: null,        // camelCase PlanDocument returned by POST /api/tasks
    edits: {},         // { [stepId]: { instruction } } — local card edits only
    status: "editing", // 'editing' | 'submitting' | 'submitted' | 'error'
    error: null,       // composer/plan error message
    runNotice: null,   // visible 409 / approval-pending message from the run gate
    submittedAt: null, // ISO timestamp; set once a run request has been made
    runId: null,       // run started from this plan (T-29 frozen-plan notice)
  },
  review: initReviewState(),  // T-27..T-29 slice kept for T-36 (run-card rebuild)
  runCards: {},       // T-36 M-05 run cards, keyed by runId (run/ action slice)
};

export function initReviewState() {
  return {
    runId: null,
    run: null,          // { id, planId, status, error, startedAt, finishedAt, promptTokens, completionTokens, executions[] }
    events: [],         // [{ runId, sequence, type, payload, timestampUtc }]
    deliverable: null,  // { title, content, references, verification } from GET /api/runs/{id}/deliverable
    error: null,        // monitor-level failure (run not found, SSE dropped)
    notFound: false,    // T-29: detail fetch hit 404 — render "not found", not a spinner
    tasks: [],          // task-list slice: [{ id, planId, status, error, startedAt, ... }] (kept for T-36)
    taskFilter: "all",  // 'all' | 'running' | 'completed' | 'failed' | 'cancelled'
    activeTab: "timeline", // 'timeline' | 'findings'
  };
}

export function initRunCard(runId) {
  return {
    runId,
    run: null,          // GET /api/runs/{id} shape, event-patched between refreshes
    events: [],         // snapshot-then-live envelopes, oldest first
    deliverable: null,  // { title, content, references, verification } when present
    error: null,        // detail/stream failure (the snapshot still renders)
    notFound: false,    // 404 from the detail fetch — "run no longer exists"
    reconnecting: false,// live subscription dropped; banner + REST truth
    cancelNote: null,   // 409 second-cancel / terminal-cancel message
  };
}

export function initWorkspaceState() {
  return {
    ...initialWorkspaceState,
    sessionId: readSessionId(),
    railOpen: readRailOpen(),
  };
}

export function mapServerMessages(rows) {
  return rows.map((row, index) => ({
    id: `srv-${index}-${row.role}`,
    kind: row.role === "user" ? "user" : "assistant",
    content: row.content,
    at: Date.now() - (rows.length - index),
  }));
}

/*
Action shapes (type -> payload):
  DOCS_LOADED      { docs }                         replace docs list (GET /api/docs)
  DOC_REMOVED      { docId }                        drop from scope; close its drawer view
  MSG_APPENDED     { msgs }                         push messages onto the stream
  MSG_PATCHED      { id, patch }                    patch = fn(msg) -> msg; used by the
                                                    streaming reveal pump (the one action that
                                                    carries a function, called from the hook only)
  MSG_REMOVED      { id }                           remove an empty assistant placeholder on error
  INPUT_SET        { value }                        composer value
  BUSY_SET         { value }
  UPLOADING_SET    { value }
  PLAN_TOGGLE_SET  { value }
  SCOPE_ALL        {}                               retrieval scope = all documents
  SCOPE_TOGGLE     { docId }                        toggle one document in a custom scope
  RUNS_SET         { runs }                         rail Runs section (GET /api/runs)
  SEND_FAILED_SET  { body } | null                  M-08c Try again payload
  ANNOUNCE         { text }                         polite live-region (latest wins)
  ALERT            { text }                         assertive live-region
  TOAST_SHOW       { id, message }
  TOAST_DISMISS    { id }
  DRAWER_OPEN      { drawerType, payload }
  DRAWER_PATCH     { payload }
  DRAWER_CLOSE     {}
  RAIL_SET         { open }                         rail collapsed/expanded (persisted)
  -- delegate (T-26 slice, kept for T-35) --
  DELEGATE_TASK_SET | DELEGATE_SCOPE_TOGGLE | DELEGATE_STATUS_SET | DELEGATE_PLAN_SET
  DELEGATE_STEP_EDIT | DELEGATE_STEP_ADD | DELEGATE_STEP_DELETE | DELEGATE_STEP_MOVE
  DELEGATE_RUN_RESULT
  -- review run monitor (T-27..T-29 slice, kept for T-36) --
  REVIEW_OPEN | REVIEW_RUN_SET | REVIEW_EVENT | REVIEW_DELIVERABLE_SET | REVIEW_ERROR
  REVIEW_NOT_FOUND | REVIEW_TASKS_SET | REVIEW_TASK_FILTER_SET | REVIEW_TAB_SET
  -- run card (T-36 M-05 slice, keyed by runId; `run/` prefix is the T-35 handoff) --
  run/open { runId } | run/set { runId, run } | run/event { envelope }
  run/deliverable { runId, deliverable } | run/error { runId, error }
  run/not-found { runId } | run/reconnecting { runId, value } | run/cancel-note { runId, note }
*/
export function reducer(state, action) {
  switch (action.type) {
    case "SESSIONS_SET":
      return { ...state, sessions: action.sessions };
    case "SESSION_ID_SET":
      return { ...state, sessionId: action.sessionId };
    case "SESSION_LOADED":
      return {
        ...state,
        sessionId: action.sessionId,
        messages: action.messages,
        scope: { mode: "all", ids: [] },
      };
    case "DOCS_LOADED":
      return { ...state, docs: action.docs };
    case "DOC_REMOVED": {
      // The stream is the history — an M-02 message about a since-removed
      // document stays. Only the live references move: scope + drawer.
      const ids = state.scope.ids.filter(id => id !== action.docId);
      return {
        ...state,
        scope: ids.length ? { mode: "custom", ids } : { mode: "all", ids: [] },
        drawer:
          state.drawer?.type === "chunks" && state.drawer.payload.id === action.docId
            ? null
            : state.drawer,
      };
    }
    case "MSG_APPENDED":
      return { ...state, messages: [...state.messages, ...action.msgs] };
    case "MSG_PATCHED": {
      const i = state.messages.findIndex(m => m.id === action.id);
      if (i < 0) return state;
      const messages = state.messages.slice();
      messages[i] = action.patch(messages[i]);
      return { ...state, messages };
    }
    case "MSG_REMOVED":
      return { ...state, messages: state.messages.filter(m => m.id !== action.id) };
    case "INPUT_SET":
      return { ...state, input: action.value };
    case "BUSY_SET":
      return { ...state, busy: action.value };
    case "UPLOADING_SET":
      return { ...state, uploading: action.value };
    case "PLAN_TOGGLE_SET":
      return { ...state, planToggle: action.value };
    case "SCOPE_ALL":
      return { ...state, scope: { mode: "all", ids: [] } };
    case "SCOPE_TOGGLE": {
      const ids = state.scope.ids.includes(action.docId)
        ? state.scope.ids.filter(id => id !== action.docId)
        : [...state.scope.ids, action.docId];
      return { ...state, scope: ids.length ? { mode: "custom", ids } : { mode: "all", ids: [] } };
    }
    case "RUNS_SET":
      return { ...state, runs: action.runs.slice(0, 8) };
    case "SEND_FAILED_SET":
      return { ...state, lastFailedSend: action.body ?? null };
    case "ANNOUNCE":
      return { ...state, announce: action.text };
    case "ALERT":
      return { ...state, alert: action.text };
    case "TOAST_SHOW":
      return { ...state, toasts: [...state.toasts, { id: action.id, message: action.message }] };
    case "TOAST_DISMISS":
      return { ...state, toasts: state.toasts.filter(t => t.id !== action.id) };
    case "DRAWER_OPEN":
      return { ...state, drawer: { type: action.drawerType, payload: action.payload } };
    case "DRAWER_PATCH":
      return state.drawer
        ? { ...state, drawer: { ...state.drawer, payload: action.payload } }
        : state;
    case "DRAWER_CLOSE":
      return { ...state, drawer: null };
    case "RAIL_SET":
      return { ...state, railOpen: action.open };
    case "DELEGATE_TASK_SET":
      return { ...state, delegate: { ...state.delegate, taskText: action.value } };
    case "DELEGATE_SCOPE_TOGGLE": {
      const scope = state.delegate.scope.includes(action.docId)
        ? state.delegate.scope.filter(id => id !== action.docId)
        : [...state.delegate.scope, action.docId];
      return { ...state, delegate: { ...state.delegate, scope } };
    }
    case "DELEGATE_STATUS_SET":
      return {
        ...state,
        delegate: { ...state.delegate, status: action.status, error: action.error ?? null },
      };
    case "DELEGATE_PLAN_SET": {
      // A fresh plan (submit or regenerate) replaces the cards. Local
      // instruction edits survive only where the new plan reused the same
      // step id — best effort, since the planner may renumber everything.
      const edits = {};
      for (const step of action.plan?.steps ?? []) {
        if (state.delegate.edits[step.id]) edits[step.id] = state.delegate.edits[step.id];
      }
      return {
        ...state,
        delegate: {
          ...state.delegate,
          planId: action.planId,
          plan: action.plan,
          edits,
          status: "submitted",
          error: null,
          runNotice: null,
          submittedAt: null,
          runId: null,
        },
      };
    }
    case "DELEGATE_STEP_EDIT":
      return {
        ...state,
        delegate: {
          ...state.delegate,
          edits: { ...state.delegate.edits, [action.stepId]: { instruction: action.instruction } },
        },
      };
    case "DELEGATE_STEP_ADD": {
      if (!state.delegate.plan) return state;
      const steps = [...state.delegate.plan.steps];
      let n = steps.length;
      let id = `local-${n}`;
      while (steps.some(s => s.id === id)) id = `local-${++n}`;
      const prev = steps[steps.length - 1];
      steps.push({
        id,
        agent: "retriever",
        title: "New step",
        instruction: "Describe what this step should do.",
        dependsOn: prev ? [prev.id] : [],
        inputScope: { documentIds: [...state.delegate.scope] },
        tools: [],
      });
      return { ...state, delegate: { ...state.delegate, plan: { ...state.delegate.plan, steps } } };
    }
    case "DELEGATE_STEP_DELETE": {
      if (!state.delegate.plan) return state;
      const steps = state.delegate.plan.steps.filter(s => s.id !== action.stepId);
      const edits = { ...state.delegate.edits };
      delete edits[action.stepId];
      return {
        ...state,
        delegate: { ...state.delegate, plan: { ...state.delegate.plan, steps }, edits },
      };
    }
    case "DELEGATE_STEP_MOVE": {
      if (!state.delegate.plan) return state;
      const steps = [...state.delegate.plan.steps];
      const i = steps.findIndex(s => s.id === action.stepId);
      const j = i + action.dir;
      if (i < 0 || j < 0 || j >= steps.length) return state;
      [steps[i], steps[j]] = [steps[j], steps[i]];
      return { ...state, delegate: { ...state.delegate, plan: { ...state.delegate.plan, steps } } };
    }
    case "DELEGATE_RUN_RESULT":
      return {
        ...state,
        delegate: {
          ...state.delegate,
          submittedAt: action.submittedAt,
          runNotice: action.runNotice ?? null,
          runId: action.runId ?? null,
        },
      };
    case "REVIEW_OPEN":
      if (state.review.runId === action.runId) return state;
      // The task list and its filter survive opening a run; the tab resets
      // to Timeline so a fresh monitor always lands on the audit view.
      return {
        ...state,
        review: {
          ...initReviewState(),
          runId: action.runId,
          tasks: state.review.tasks,
          taskFilter: state.review.taskFilter,
        },
      };
    case "REVIEW_RUN_SET": {
      if (state.review.runId !== action.runId) return state;
      return { ...state, review: { ...state.review, run: action.run, error: null } };
    }
    case "REVIEW_EVENT": {
      if (state.review.runId !== action.envelope.runId) return state;
      return {
        ...state,
        review: {
          ...state.review,
          events: [...state.review.events, action.envelope],
          run: patchRunFromEvent(state.review.run, action.envelope),
        },
      };
    }
    case "REVIEW_DELIVERABLE_SET": {
      if (state.review.runId !== action.runId) return state;
      return { ...state, review: { ...state.review, deliverable: action.deliverable } };
    }
    case "REVIEW_ERROR": {
      if (state.review.runId !== action.runId) return state;
      return { ...state, review: { ...state.review, error: action.error } };
    }
    case "REVIEW_NOT_FOUND": {
      if (state.review.runId !== action.runId) return state;
      return { ...state, review: { ...state.review, notFound: true } };
    }
    case "REVIEW_TASKS_SET":
      return { ...state, review: { ...state.review, tasks: action.tasks } };
    case "REVIEW_TASK_FILTER_SET":
      return { ...state, review: { ...state.review, taskFilter: action.filter } };
    case "REVIEW_TAB_SET":
      return { ...state, review: { ...state.review, activeTab: action.tab } };
    // ---- T-36 run-card slice (M-05), action prefix `run/`, keyed by runId --
    // T-35 coordination: `run/open { runId }` is the handoff entry point.
    // When T-35's Approve & run creates a run it dispatches run/open (and
    // appends/focuses the M-05 message); useWorkspace.openRun implements the
    // subscribe + append path both callers share.
    case "run/open": {
      if (state.runCards[action.runId]) return state;
      return {
        ...state,
        runCards: { ...state.runCards, [action.runId]: initRunCard(action.runId) },
      };
    }
    case "run/set": {
      const card = state.runCards[action.runId];
      if (!card) return state;
      return {
        ...state,
        runCards: { ...state.runCards, [action.runId]: { ...card, run: action.run, error: null } },
      };
    }
    case "run/event": {
      const card = state.runCards[action.envelope.runId];
      if (!card) return state;
      return {
        ...state,
        runCards: {
          ...state.runCards,
          [action.envelope.runId]: {
            ...card,
            events: [...card.events, action.envelope],
            run: patchRunFromEvent(card.run, action.envelope),
          },
        },
      };
    }
    case "run/deliverable": {
      const card = state.runCards[action.runId];
      if (!card) return state;
      return {
        ...state,
        runCards: { ...state.runCards, [action.runId]: { ...card, deliverable: action.deliverable } },
      };
    }
    case "run/error": {
      const card = state.runCards[action.runId];
      if (!card) return state;
      return {
        ...state,
        runCards: { ...state.runCards, [action.runId]: { ...card, error: action.error } },
      };
    }
    case "run/not-found": {
      const card = state.runCards[action.runId];
      if (!card) return state;
      return {
        ...state,
        runCards: { ...state.runCards, [action.runId]: { ...card, notFound: true } },
      };
    }
    case "run/reconnecting": {
      const card = state.runCards[action.runId];
      if (!card) return state;
      return {
        ...state,
        runCards: { ...state.runCards, [action.runId]: { ...card, reconnecting: action.value } },
      };
    }
    case "run/cancel-note": {
      const card = state.runCards[action.runId];
      if (!card) return state;
      return {
        ...state,
        runCards: { ...state.runCards, [action.runId]: { ...card, cancelNote: action.note ?? null } },
      };
    }
    default:
      return state;
  }
}

// Seed a run stub from the first event (before the detail fetch lands) and
// patch status/token/error fields as lifecycle events arrive. Payload-only
// fields (planId, goal, tokens) ride along so L0 can show them immediately.
function patchRunFromEvent(run, envelope) {
  const { type, payload } = envelope;
  if (type === "run.started") {
    return { ...(run ?? { id: envelope.runId }), status: "running", error: null,
      planId: payload?.planId ?? run?.planId, startedAt: run?.startedAt ?? envelope.timestampUtc };
  }
  if (type === "run.completed") {
    return { ...(run ?? { id: envelope.runId }), status: "completed",
      promptTokens: payload?.promptTokens ?? run?.promptTokens,
      completionTokens: payload?.completionTokens ?? run?.completionTokens,
      finishedAt: run?.finishedAt ?? envelope.timestampUtc };
  }
  if (type === "run.failed") {
    return { ...(run ?? { id: envelope.runId }), status: "failed", error: payload?.error ?? run?.error ?? "Run failed",
      finishedAt: run?.finishedAt ?? envelope.timestampUtc };
  }
  if (type === "run.cancelled") {
    // D-19: published exactly once by the CAS; rows settle skipped on the
    // detail refresh that follows.
    return { ...(run ?? { id: envelope.runId }), status: "cancelled",
      finishedAt: run?.finishedAt ?? envelope.timestampUtc };
  }
  if (type === "error") {
    return { ...(run ?? { id: envelope.runId }), error: payload?.message ?? run?.error };
  }
  return run ?? { id: envelope.runId, status: "pending" };
}

// ---- Pure derivations kept verbatim (ReviewView consumed them; T-36's run
// card is their successor) ---------------------------------------------------

const EVENT_TYPES = new Set(["run.started", "step.started", "step.retrying", "step.output",
  "run.progress", "run.failed", "run.completed", "deliverable", "error"]);

export function deriveTimeline(run, events) {
  const rows = new Map();
  for (const exec of run?.executions ?? []) {
    rows.set(exec.stepId, {
      stepId: exec.stepId,
      agent: exec.agent,
      instruction: exec.instruction ?? "",
      status: exec.status ?? "queued",
      attempt: exec.attempt ?? 1,
      output: exec.output ?? null,
      startedAt: exec.startedAt ?? null,
      finishedAt: exec.finishedAt ?? null,
      promptTokens: exec.promptTokens ?? 0,
      completionTokens: exec.completionTokens ?? 0,
    });
  }
  let order = rows.size;
  for (const ev of events) {
    if (!EVENT_TYPES.has(ev.type)) continue;
    const p = ev.payload ?? {};
    if (ev.type === "step.started") {
      const row = rows.get(p.stepId) ?? blankRow(p.stepId, p.agent, order++);
      rows.set(p.stepId, {
        ...row,
        agent: row.agent ?? p.agent,
        status: "running",
        startedAt: row.startedAt ?? ev.timestampUtc,
        finishedAt: row.finishedAt ?? null,
      });
    } else if (ev.type === "step.retrying") {
      const row = rows.get(p.stepId) ?? blankRow(p.stepId, undefined, order++);
      rows.set(p.stepId, { ...row, status: "running", attempt: p.attempt ?? row.attempt, retried: true });
    } else if (ev.type === "step.output") {
      const row = rows.get(p.stepId) ?? blankRow(p.stepId, undefined, order++);
      rows.set(p.stepId, { ...row, status: "succeeded", output: p.output ?? row.output, finishedAt: row.finishedAt ?? ev.timestampUtc });
    }
  }
  // A live run.failed lands before the refreshed detail: the step still
  // marked running is the one that exhausted its attempts.
  if (events.some(ev => ev.type === "run.failed")) {
    for (const [stepId, row] of rows) {
      if (row.status === "running") rows.set(stepId, { ...row, status: "failed" });
    }
  }
  return [...rows.values()];
}

function blankRow(stepId, agent, order) {
  return { stepId, agent, instruction: "", status: "queued", attempt: 1, output: null,
    startedAt: null, finishedAt: null, promptTokens: 0, completionTokens: 0, order };
}

const FEED_TEMPLATES = {
  "run.started": (p) => ({ text: `Run started — ${p?.goal || "task in progress"}`, tone: "info" }),
  "step.started": (p, label) => ({ text: `Step ${label.num} started — ${label.title}`, tone: "info" }),
  "step.retrying": (p, label) => ({ text: `Step ${label.num} retried (attempt ${p?.attempt})${p?.error ? ` — ${p.error}` : ""}`, tone: "warn" }),
  "step.output": (p, label) => ({ text: `Step ${label.num} finished`, tone: "ok" }),
  "run.failed": (p) => ({ text: `Run failed — ${p?.error ?? "unknown error"}`, tone: "danger" }),
  "run.completed": () => ({ text: "Run completed", tone: "ok" }),
  deliverable: (p) => ({ text: `Deliverable ready — ${p?.title ?? "report"}`, tone: "ok" }),
  error: (p) => ({ text: `Stream error — ${p?.message ?? "unknown error"}`, tone: "danger" }),
};

export function deriveFeed(run, events, rows) {
  const label = stepLabeler(run, rows);
  const feed = [];
  for (const ev of events) {
    const tpl = FEED_TEMPLATES[ev.type];
    if (tpl) feed.push({ id: `${ev.sequence}-${ev.type}`, timestamp: ev.timestampUtc, ...tpl(ev.payload ?? {}, label(ev.payload?.stepId)) });
  }
  return feed;
}

function stepLabeler(run, rows) {
  const byStep = new Map();
  rows.forEach((row, i) => byStep.set(row.stepId, i + 1));
  return stepId => {
    const num = byStep.get(stepId) ?? rows.length + 1;
    const row = rows.find(r => r.stepId === stepId);
    const exec = run?.executions?.find(e => e.stepId === stepId);
    const instruction = row?.instruction ?? exec?.instruction ?? "";
    const title = instruction.length > 40 ? instruction.slice(0, 40).trimEnd() + "…" : instruction;
    return { num, title };
  };
}

export function deriveProgress(run, events) {
  for (let i = events.length - 1; i >= 0; i--) {
    const ev = events[i];
    if (ev.type === "run.progress") {
      return { completedSteps: ev.payload?.completedSteps ?? 0, totalSteps: ev.payload?.totalSteps ?? 0 };
    }
  }
  if (run?.executions?.length) {
    const done = run.executions.filter(e => e.status === "succeeded").length;
    return { completedSteps: done, totalSteps: run.executions.length };
  }
  return null;
}
