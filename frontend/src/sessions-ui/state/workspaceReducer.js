// Workspace state for the chat-first single-session UI (spec §4).

export function parseHash(hash) {
  const path = hash.replace(/^#\/?/, "");
  if (path === "" || path === "chat") return { mode: "chat", staleBookmark: false };
  return { mode: "chat", staleBookmark: true };
}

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
    return stored === null ? false : stored === "1";
  } catch {
    return false;
  }
}

export function writeRailOpen(open) {
  try {
    localStorage.setItem("docai.railOpen", open ? "1" : "0");
  } catch {
    // Non-durable rail state is acceptable.
  }
}

export const initialWorkspaceState = {
  docs: [],
  sessionId: null,
  messages: [],
  busy: false,
  uploading: false,
  input: "",
  scope: { mode: "all", ids: [] },
  sessions: [],
  lastFailedSend: null,
  announce: null,
  alert: null,
  railOpen: false,
  drawer: null,
  toasts: [],
};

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
        docs: [],
        scope: { mode: "all", ids: [] },
      };
    case "DOCS_LOADED":
      return { ...state, docs: action.docs };
    case "DOC_REMOVED": {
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
    case "SCOPE_ALL":
      return { ...state, scope: { mode: "all", ids: [] } };
    case "SCOPE_TOGGLE": {
      const ids = state.scope.ids.includes(action.docId)
        ? state.scope.ids.filter(id => id !== action.docId)
        : [...state.scope.ids, action.docId];
      return { ...state, scope: ids.length ? { mode: "custom", ids } : { mode: "all", ids: [] } };
    }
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
    default:
      return state;
  }
}