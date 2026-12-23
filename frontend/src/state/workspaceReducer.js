// Workspace state machine (T-24).
// Single useReducer holding all workspace state. Hash routing (#/ask,
// #/delegate, #/review/:taskId) is parsed here; the mode and selected review
// task survive a reload because they are re-derived from location.hash on init.

// Modes: 'ask' (per-doc chat, fully functional) | 'delegate' (composer +
// editable plan cards, T-26) | 'review' (live run monitor, T-27).
export function parseHash(hash) {
  const path = hash.replace(/^#\/?/, "");
  if (path.startsWith("delegate")) return { mode: "delegate", reviewTaskId: null };
  if (path === "review" || path.startsWith("review/")) {
    const id = path.slice("review/".length);
    return { mode: "review", reviewTaskId: id ? decodeURIComponent(id) : null };
  }
  return { mode: "ask", reviewTaskId: null };
}

export const initialWorkspaceState = {
  docs: [],            // [{ id, name, chunks, uploadedAt }] — live from GET /api/docs
  activeDocId: null,
  chats: {},           // { [docId]: { sessionId, msgs: [{ role, content, trace?, stats? }] } } — in-memory this case
  tasks: [],           // placeholder this case; wired to backend in T-28
  deliverables: [],    // placeholder this case; wired in T-28
  review: initReviewState(),  // T-27 live run monitor: { runId, run, events, deliverable, error }
  mode: "ask",         // 'ask' | 'delegate' | 'review' — derived from location.hash
  reviewTaskId: null,  // selected task for #/review/:taskId
  drawer: null,        // universal right inspector: { type: 'chunks', payload } | null
  toasts: [],          // [{ id, message }]
  busy: false,         // a chat response is streaming/revealing
  uploading: false,    // a document upload/embed is in flight
  input: "",           // chat composer value
  delegate: {          // T-26 delegate mode: composer -> plan -> approve & run
    taskText: "",
    scope: [],         // selected documentIds; [] = all documents
    planId: null,
    plan: null,        // camelCase PlanDocument returned by POST /api/tasks
    edits: {},         // { [stepId]: { instruction } } — local card edits only
    status: "editing", // 'editing' | 'submitting' | 'submitted' | 'error'
    error: null,       // composer/plan error message
    runNotice: null,   // visible 409 / approval-pending message from the run gate
    submittedAt: null, // ISO timestamp; set once a run request has been made
    runId: null,       // run started from this plan (T-29: the frozen-plan notice links to its review view)
  },
};

// T-27 review slice: raw monitor data only. `run` is the camelCase detail
// from GET /api/runs/{id} (or an event-seeded stub before the fetch lands);
// `events` are the SSE envelopes in arrival order (snapshot-then-live). The
// timeline and activity feed are PURE derivations (deriveTimeline /
// deriveFeed below) so a reload mid-run converges no matter whether the
// detail fetch or the snapshot replay lands first.
// T-28 extends the slice with the Review task list (`tasks` from
// GET /api/runs, `taskFilter` drives the ?status= refetch), the detail's
// `activeTab` (Timeline | Findings), and the structured deliverable payload
// { title, content, references, verification }.
export function initReviewState() {
  return {
    runId: null,
    run: null,          // { id, planId, status, error, startedAt, finishedAt, promptTokens, completionTokens, executions[] }
    events: [],         // [{ runId, sequence, type, payload, timestampUtc }]
    deliverable: null,  // { title, content, references, verification } from GET /api/runs/{id}/deliverable
    error: null,        // monitor-level failure (run not found, SSE dropped)
    notFound: false,    // T-29: detail fetch hit 404 — render "Task not found", not a spinner
    tasks: [],          // T-28 task list: [{ id, planId, status, error, startedAt, finishedAt, promptTokens, completionTokens, createdAt }]
    taskFilter: "all",  // 'all' | 'running' | 'completed' | 'failed' | 'cancelled'
    activeTab: "timeline", // 'timeline' | 'findings'
  };
}

export function initWorkspaceState() {
  return { ...initialWorkspaceState, ...parseHash(location.hash) };
}

/*
Action shapes (type -> payload):
  DOCS_LOADED      { docs }                         replace docs list
  DOC_SELECTED     { docId }                        set activeDocId
  CHAT_ENSURED     { docId, chat }                  add per-doc chat if absent
  CHAT_APPENDED    { docId, msgs }                  push messages onto that chat
  CHAT_PATCH_LAST  { docId, patch }                 patch = fn(lastMsg) -> msg; used by the
                                                    streaming reveal pump (the one action that
                                                    carries a function, called from the hook only)
  INPUT_SET        { value }                        chat composer value
  BUSY_SET         { value }
  UPLOADING_SET    { value }
  TOAST_SHOW       { id, message }
  TOAST_DISMISS    { id }
  DRAWER_OPEN      { type, payload }                open universal inspector
  DRAWER_PATCH     { payload }                      replace payload of the open drawer
  DRAWER_CLOSE     {}
  ROUTE_PARSED     { mode, reviewTaskId }           apply parseHash(location.hash)
  DOC_REMOVED      { docId }                        drop chat + active/ drawer references
  -- delegate (T-26) --
  DELEGATE_TASK_SET    { value }                    task brief text
  DELEGATE_SCOPE_TOGGLE{ docId }                    toggle a document in the run scope
  DELEGATE_STATUS_SET  { status, error? }           editing | submitting | submitted | error
  DELEGATE_PLAN_SET    { planId, plan }             install returned plan (submit or regenerate);
                                                    local edits survive only where step ids match
  DELEGATE_STEP_EDIT   { stepId, instruction }      edit one card's instruction
  DELEGATE_STEP_ADD    {}                           append a local step card with default instruction
  DELEGATE_STEP_DELETE { stepId }
  DELEGATE_STEP_MOVE   { stepId, dir }              dir -1 = up, +1 = down
  DELEGATE_RUN_RESULT  { submittedAt, runNotice? }  frozen banner timestamp + optional 409 notice
  -- review run monitor (T-27) --
  REVIEW_OPEN          { runId }                    switch the monitor to a run (fresh slice)
  REVIEW_RUN_SET       { runId, run }               install GET /api/runs/{id} detail; ignored for a stale run
  REVIEW_EVENT         { envelope }                 one SSE envelope; appends + seeds/patches run status
  REVIEW_DELIVERABLE_SET { runId, deliverable }     { title, content, references, verification }; ignored for a stale run
  REVIEW_ERROR         { runId, error }             monitor-level failure; ignored for a stale run
  REVIEW_NOT_FOUND     { runId }                    detail fetch 404 — "Task not found" empty state (T-29)
  -- review task list + findings (T-28) --
  REVIEW_TASKS_SET     { tasks }                    install GET /api/runs[?status=] list
  REVIEW_TASK_FILTER_SET { filter }                 task-list filter chip ('all' = no ?status param)
  REVIEW_TAB_SET       { tab }                      detail tabs: 'timeline' | 'findings'
*/
export function reducer(state, action) {
  switch (action.type) {
    case "DOCS_LOADED":
      return { ...state, docs: action.docs };
    case "DOC_SELECTED":
      return { ...state, activeDocId: action.docId, input: "" };
    case "CHAT_ENSURED":
      return state.chats[action.docId]
        ? state
        : { ...state, chats: { ...state.chats, [action.docId]: action.chat } };
    case "CHAT_APPENDED":
      return {
        ...state,
        chats: {
          ...state.chats,
          [action.docId]: {
            ...state.chats[action.docId],
            msgs: [...state.chats[action.docId].msgs, ...action.msgs],
          },
        },
      };
    case "CHAT_PATCH_LAST": {
      const chat = state.chats[action.docId];
      if (!chat || chat.msgs.length === 0) return state;
      const last = chat.msgs[chat.msgs.length - 1];
      return {
        ...state,
        chats: {
          ...state.chats,
          [action.docId]: {
            ...chat,
            msgs: [...chat.msgs.slice(0, -1), action.patch(last)],
          },
        },
      };
    }
    case "INPUT_SET":
      return { ...state, input: action.value };
    case "BUSY_SET":
      return { ...state, busy: action.value };
    case "UPLOADING_SET":
      return { ...state, uploading: action.value };
    case "TOAST_SHOW":
      return { ...state, toasts: [...state.toasts, { id: action.id, message: action.message }] };
    case "TOAST_DISMISS":
      return { ...state, toasts: state.toasts.filter(t => t.id !== action.id) };
    case "DRAWER_OPEN":
      return { ...state, drawer: { type: action.type, payload: action.payload } };
    case "DRAWER_PATCH":
      return state.drawer
        ? { ...state, drawer: { ...state.drawer, payload: action.payload } }
        : state;
    case "DRAWER_CLOSE":
      return { ...state, drawer: null };
    case "ROUTE_PARSED":
      return { ...state, mode: action.mode, reviewTaskId: action.reviewTaskId };
    case "DOC_REMOVED": {
      const chats = { ...state.chats };
      delete chats[action.docId];
      // Drop the removed doc from the ask scope; an empty custom scope
      // collapses back to "All documents".
      const ids = state.askScope.ids.filter(id => id !== action.docId);
      const askScope = ids.length ? { mode: "custom", ids } : { mode: "all", ids: [] };
      return {
        ...state,
        chats,
        askScope,
        activeDocId: state.activeDocId === action.docId ? null : state.activeDocId,
        drawer:
          state.drawer?.type === "chunks" && state.drawer.payload.id === action.docId
            ? null
            : state.drawer,
      };
    }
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
      // T-29: the detail fetch 404'd — a distinct flag so the view renders the
      // "Task not found" empty state instead of the run-restore spinner.
      if (state.review.runId !== action.runId) return state;
      return { ...state, review: { ...state.review, notFound: true } };
    }
    case "REVIEW_TASKS_SET":
      return { ...state, review: { ...state.review, tasks: action.tasks } };
    case "REVIEW_TASK_FILTER_SET":
      return { ...state, review: { ...state.review, taskFilter: action.filter } };
    case "REVIEW_TAB_SET":
      return { ...state, review: { ...state.review, activeTab: action.tab } };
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
  if (type === "error") {
    return { ...(run ?? { id: envelope.runId }), error: payload?.message ?? run?.error };
  }
  return run ?? { id: envelope.runId, status: "pending" };
}

// ---- T-27 pure derivations (used by ReviewView via useMemo) ----------------

const EVENT_TYPES = new Set(["run.started", "step.started", "step.retrying", "step.output",
  "run.progress", "run.failed", "run.completed", "deliverable", "error"]);

// Timeline rows: one per plan step. Seeded from the run detail's executions
// (the auditable persisted state), then every stored envelope is folded on
// top in order — the same fold a pure snapshot rebuild performs, so a reload
// mid-run converges to identical rows. Order: executions first (plan step
// order), then any event-only steps appended in first-seen order.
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
  "run.started": (p, label) => ({ text: `Run started — ${p?.goal || "task in progress"}`, tone: "info" }),
  "step.started": (p, label) => ({ text: `Step ${label.num} started — ${label.title}`, tone: "info" }),
  "step.retrying": (p, label) => ({ text: `Step ${label.num} retried (attempt ${p?.attempt})${p?.error ? ` — ${p.error}` : ""}`, tone: "warn" }),
  "step.output": (p, label) => ({ text: `Step ${label.num} finished`, tone: "ok" }),
  "run.failed": (p) => ({ text: `Run failed — ${p?.error ?? "unknown error"}`, tone: "danger" }),
  "run.completed": () => ({ text: "Run completed", tone: "ok" }),
  deliverable: (p) => ({ text: `Deliverable ready — ${p?.title ?? "report"}`, tone: "ok" }),
  error: (p) => ({ text: `Stream error — ${p?.message ?? "unknown error"}`, tone: "danger" }),
};

// L1 activity feed: plain-language sentences, oldest→newest (rendered newest
// at bottom, auto-scrolled). Numbers come from the row order deriveTimeline
// produces so "Step 2" always means the same step as the timeline.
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

// L0 progress: the last run.progress envelope wins (live truth); before any
// arrives, the detail's execution counts stand in (snapshot restore).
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
