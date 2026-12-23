import { useCallback, useEffect, useReducer, useRef } from "react";
import { initWorkspaceState, parseHash, reducer } from "./workspaceReducer.js";
import { readSse } from "../hooks/useEventStream.js";

async function readApiError(res) {
  const text = await res.text().catch(() => "");
  if (!text) return `API error ${res.status}`;
  try {
    const data = JSON.parse(text);
    return data.error || data.message || `API error ${res.status}`;
  } catch {
    return text.length <= 200 ? text : `API error ${res.status}`;
  }
}

export function useWorkspace() {
  const [state, dispatch] = useReducer(reducer, undefined, initWorkspaceState);
  const bottom = useRef();
  const sending = useRef(false);
  const toastId = useRef(0);
  const toastTimers = useRef(new Map());
  const revealQueue = useRef([]);
  const revealTimer = useRef(null);
  const streamDone = useRef(false);

  const activeChat = state.activeDocId ? state.chats[state.activeDocId] : null;
  const activeDoc = state.docs.find(doc => doc.id === state.activeDocId);
  const msgs = activeChat?.msgs ?? [];

  function showToast(message) {
    const id = ++toastId.current;
    dispatch({ type: "TOAST_SHOW", id, message: String(message) });
    const timer = setTimeout(() => {
      dispatch({ type: "TOAST_DISMISS", id });
      toastTimers.current.delete(id);
    }, 6000);
    toastTimers.current.set(id, timer);
  }

  function dismissToast(id) {
    clearTimeout(toastTimers.current.get(id));
    toastTimers.current.delete(id);
    dispatch({ type: "TOAST_DISMISS", id });
  }

  const loadDocs = useCallback(() => fetch("/api/docs")
    .then(async r => {
      if (!r.ok) throw new Error(await readApiError(r));
      dispatch({ type: "DOCS_LOADED", docs: await r.json() });
    })
    .catch(err => showToast(err?.message ?? String(err))), []);
  useEffect(() => { loadDocs(); }, [loadDocs]);
  useEffect(() => {
    const timers = toastTimers.current;
    return () => {
      timers.forEach(clearTimeout);
      if (revealTimer.current) clearInterval(revealTimer.current);
    };
  }, []);

  // Hash routing: the shell owns '#/ask' (default), '#/delegate', '#/review/:taskId'.
  // Mode switches and deep links flow through hashchange -> ROUTE_PARSED.
  useEffect(() => {
    const onHash = () => dispatch({ type: "ROUTE_PARSED", ...parseHash(location.hash) });
    window.addEventListener("hashchange", onHash);
    return () => window.removeEventListener("hashchange", onHash);
  }, []);

  function setMode(mode, taskId = null) {
    if (mode === "review") {
      if (taskId) {
        const next = `#/review/${encodeURIComponent(taskId)}`;
        if (location.hash !== next) location.hash = next;
        return;
      }
      // Re-clicking the Review segment keeps an already-selected task.
      if (location.hash.startsWith("#/review")) return;
      location.hash = "#/review";
      return;
    }
    const next = `#/${mode}`;
    if (location.hash !== next) location.hash = next;
  }

  function selectReviewTask(taskId) {
    setMode("review", taskId);
  }

  async function upload(e) {
    const f = e.target.files[0]; if (!f) return;
    if (state.uploading || sending.current) {
      showToast("Wait for the current response to finish.");
      e.target.value = "";
      return;
    }
    if (!/\.(txt|md)$/i.test(f.name)) {
      showToast("Only .txt and .md files are supported.");
      e.target.value = "";
      return;
    }
    const fd = new FormData(); fd.append("file", f);
    dispatch({ type: "UPLOADING_SET", value: true });
    try {
      const res = await fetch("/api/docs", { method: "POST", body: fd });
      if (!res.ok) throw new Error(await readApiError(res));
      const data = await res.json();
      if (!data.id) throw new Error("Upload did not return a document id");
      dispatch({ type: "CHAT_ENSURED", docId: data.id, chat: { sessionId: crypto.randomUUID(), msgs: [] } });
      dispatch({ type: "DOC_SELECTED", docId: data.id });
      dispatch({ type: "DRAWER_CLOSE" });
    } catch (err) {
      showToast(err?.message ?? String(err));
    } finally {
      dispatch({ type: "UPLOADING_SET", value: false }); e.target.value = ""; loadDocs();
    }
  }

  async function openChunks(doc, focusText = null) {
    dispatch({ type: "DRAWER_OPEN", type: "chunks", payload: { id: doc.id, name: doc.name, loading: true, chunks: [], totalChunks: doc.chunks ?? 0, error: null, focusIndex: null } });
    try {
      const res = await fetch(`/api/docs/${doc.id}/chunks`);
      if (!res.ok) throw new Error(await readApiError(res));
      const data = await res.json();
      // T-25: an evidence source's text IS the chunk text verbatim, so an
      // exact match resolves which chunk to focus (null when not found).
      const found = focusText ? (data.chunks ?? []).findIndex(c => c.text === focusText) : -1;
      dispatch({ type: "DRAWER_PATCH", payload: { id: doc.id, name: doc.name, ...data, loading: false, error: null, focusIndex: found >= 0 ? found : null } });
    } catch (err) {
      const message = err?.message ?? String(err);
      dispatch({ type: "DRAWER_PATCH", payload: { id: doc.id, name: doc.name, loading: false, chunks: [], totalChunks: doc.chunks ?? 0, error: message, focusIndex: null } });
      showToast(message);
    }
  }

  function inspectDoc(doc) {
    openChunks(doc);
  }

  // T-25: open the chunk drawer focused on a trace source. The trace's
  // SourceReference carries only { doc, score, text }, so the doc is resolved
  // by name against the loaded docs list.
  function openEvidence(source) {
    const doc = state.docs.find(d => d.name === source.doc);
    if (!doc) {
      showToast(`Source document "${source.doc}" is no longer available.`);
      return;
    }
    openChunks(doc, source.text);
  }

  function selectDoc(doc) {
    if (sending.current) {
      showToast("Wait for the current response to finish.");
      return;
    }
    dispatch({ type: "CHAT_ENSURED", docId: doc.id, chat: { sessionId: crypto.randomUUID(), msgs: [] } });
    dispatch({ type: "DOC_SELECTED", docId: doc.id });
  }

  async function removeDoc(id) {
    if (sending.current) {
      showToast("Wait for the current response to finish.");
      return;
    }
    try {
      const res = await fetch(`/api/docs/${id}`, { method: "DELETE" });
      if (!res.ok) throw new Error(await readApiError(res));
      dispatch({ type: "DOC_REMOVED", docId: id });
      loadDocs();
    } catch (err) {
      showToast(err?.message ?? String(err));
    }
  }

  const patchLast = (docId, fn) => {
    dispatch({ type: "CHAT_PATCH_LAST", docId, patch: fn });
  };

  function stopReveal() {
    if (revealTimer.current) {
      clearInterval(revealTimer.current);
      revealTimer.current = null;
    }
  }

  function finishRevealIfDone() {
    if (streamDone.current && revealQueue.current.length === 0) {
      stopReveal();
      sending.current = false;
      dispatch({ type: "BUSY_SET", value: false });
    }
  }

  function startReveal(docId) {
    if (revealTimer.current) return;
    revealTimer.current = setInterval(() => {
      if (revealQueue.current.length === 0) {
        stopReveal();
        finishRevealIfDone();
        return;
      }
      const word = revealQueue.current.shift();
      patchLast(docId, m => ({ ...m, content: (m.content ?? "") + word }));
    }, 25);
  }

  function enqueueToken(docId, text) {
    if (!text) return;
    revealQueue.current.push(...(text.match(/\S+\s*/g) ?? [text]));
    startReveal(docId);
  }

  async function send(e) {
    e.preventDefault();
    if (!state.input.trim() || sending.current) return;
    const docId = state.activeDocId;
    const chat = docId ? state.chats[docId] : null;
    if (!docId || !chat) {
      showToast("Upload or select a document first.");
      return;
    }
    const chatSessionId = chat.sessionId;
    sending.current = true;
    stopReveal();
    revealQueue.current = [];
    streamDone.current = false;
    const message = state.input;
    dispatch({ type: "INPUT_SET", value: "" });
    dispatch({ type: "BUSY_SET", value: true });
    dispatch({
      type: "CHAT_APPENDED",
      docId,
      msgs: [{ role: "user", content: message }, { role: "assistant", content: "" }],
    });
    try {
      // T-25: a custom scope filters retrieval server-side. "All documents"
      // (or an empty custom scope) omits documentIds entirely — the exact
      // request body the server received before scopes existed.
      const scope = state.askScope;
      const body = { sessionId: chatSessionId, message };
      if (scope.mode === "custom" && scope.ids.length > 0) body.documentIds = scope.ids;
      const res = await fetch("/api/chat", { method: "POST", headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body) });
      if (!res.ok) throw new Error(await readApiError(res));
      if (!res.body) throw new Error("Chat response has no body");
      await readSse(res, ev => {
        if (ev.type === "token") enqueueToken(docId, ev.text);
        if (ev.type === "trace") patchLast(docId, m => ({ ...m, trace: ev }));
        if (ev.type === "done") patchLast(docId, m => ({ ...m, stats: ev }));
        if (ev.type === "error") {
          stopReveal();
          revealQueue.current = [];
          patchLast(docId, m => ({ ...m, content: "⚠️ " + ev.message }));
          showToast(ev.message);
        }
      });
    } catch (err) {
      const message = err?.message ?? String(err);
      stopReveal();
      revealQueue.current = [];
      patchLast(docId, m => ({ ...m, content: "⚠️ " + message }));
      showToast(message);
    } finally {
      streamDone.current = true;
      if (revealQueue.current.length === 0) {
        stopReveal();
        sending.current = false;
        dispatch({ type: "BUSY_SET", value: false });
      }
    }
  }

  const setInput = useCallback(value => dispatch({ type: "INPUT_SET", value }), []);
  const closeDrawer = useCallback(() => dispatch({ type: "DRAWER_CLOSE" }), []);

  function toggleScopeDoc(docId) {
    dispatch({ type: "SCOPE_TOGGLE_DOC", docId, activeDocId: state.activeDocId });
  }
  function setScopeAll() {
    dispatch({ type: "SCOPE_ALL" });
  }

  return {
    state, activeChat, activeDoc, msgs, bottom,
    showToast, dismissToast, loadDocs,
    upload, selectDoc, removeDoc, inspectDoc, closeDrawer,
    send, setInput,
    setMode, selectReviewTask,
    toggleScopeDoc, setScopeAll, openEvidence,
  };
}
