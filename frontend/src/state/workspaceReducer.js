// Workspace state machine (T-24).
// Single useReducer holding all workspace state. Hash routing (#/ask,
// #/delegate, #/review/:taskId) is parsed here; the mode and selected review
// task survive a reload because they are re-derived from location.hash on init.

// Modes: 'ask' (per-doc chat, fully functional) | 'delegate' (placeholder,
// T-26) | 'review' (placeholder shell, T-28).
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
  // Ask scope (T-25): which documents the chat retrieves from.
  // mode 'all' = "All documents" = NO documentIds in the chat request (the
  // server already treats a missing DocumentIds as no filter — today's
  // behavior, preserved exactly). mode 'custom' + ids = filtered retrieval.
  askScope: { mode: "all", ids: [] },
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
  SCOPE_ALL        {}                               askScope -> "All documents" (no filter)
  SCOPE_TOGGLE_DOC { docId, activeDocId }           toggle one doc in the custom scope;
                                                    leaving 'all' seeds ids with the active doc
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
    case "SCOPE_ALL":
      return { ...state, askScope: { mode: "all", ids: [] } };
    case "SCOPE_TOGGLE_DOC": {
      if (state.askScope.mode === "all") {
        // Leaving "All documents" starts the custom scope with the current
        // doc pre-selected, plus the doc the user just checked.
        const ids = [...new Set([state.activeDocId, action.docId].filter(Boolean))];
        return { ...state, askScope: { mode: "custom", ids } };
      }
      const ids = state.askScope.ids.includes(action.docId)
        ? state.askScope.ids.filter(id => id !== action.docId)
        : [...state.askScope.ids, action.docId];
      return ids.length
        ? { ...state, askScope: { mode: "custom", ids } }
        : { ...state, askScope: { mode: "all", ids: [] } };
    }
    default:
      return state;
  }
}
