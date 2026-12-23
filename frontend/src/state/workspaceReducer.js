// Workspace state machine (T-24).
// Single useReducer holding all workspace state. Hash routing (#/ask,
// #/delegate, #/review/:taskId) is parsed here; the mode and selected review
// task survive a reload because they are re-derived from location.hash on init.

// Modes: 'ask' (per-doc chat, fully functional) | 'delegate' (composer +
// editable plan cards, T-26) | 'review' (placeholder shell, T-28).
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
  },
};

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
        },
      };
    default:
      return state;
  }
}
