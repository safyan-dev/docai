import { useCallback, useEffect, useReducer, useRef } from "react";
import {
  initWorkspaceState,
  mapServerMessages,
  parseHash,
  readSessionId,
  reducer,
  writeRailOpen,
  writeSessionId,
} from "./workspaceReducer.js";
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

function uid() {
  return typeof crypto.randomUUID === "function"
    ? crypto.randomUUID()
    : `m-${Date.now()}-${Math.random().toString(16).slice(2)}`;
}

export function useWorkspace() {
  const [state, dispatch] = useReducer(reducer, undefined, initWorkspaceState);
  const bottom = useRef();
  const sending = useRef(false);
  const sendCtrl = useRef(null);
  const toastId = useRef(0);
  const toastTimers = useRef(new Map());
  const revealQueue = useRef([]);
  const revealTimer = useRef(null);
  const streamDone = useRef(false);
  const announceState = useRef({ last: 0, timer: null, pending: null });
  const stateRef = useRef(null);          // latest state for event-handler closures
  const msgs = state.messages;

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

  // Polite live region: short self-standing announcements, latest wins,
  // throttled so a fast sequence does not machine-gun the screen reader.
  function announce(text) {
    const a = announceState.current;
    const now = Date.now();
    const flush = () => {
      a.timer = null;
      a.last = Date.now();
      if (a.pending != null) {
        dispatch({ type: "ANNOUNCE", text: a.pending });
        a.pending = null;
      }
    };
    if (now - a.last >= 2000 && !a.timer) {
      dispatch({ type: "ANNOUNCE", text });
      a.last = now;
    } else {
      a.pending = text;
      if (!a.timer) a.timer = setTimeout(flush, Math.max(0, 2000 - (now - a.last)));
    }
  }

  const loadSessionDocuments = useCallback(async (sessionId) => {
    if (!sessionId) return;
    const res = await fetch(`/api/sessions/${sessionId}/documents`);
    if (!res.ok) throw new Error(await readApiError(res));
    const rows = await res.json();
    dispatch({
      type: "DOCS_LOADED",
      docs: rows.map(row => ({
        id: row.id,
        name: row.name,
        chunks: row.chunks,
        uploadedAt: row.uploadedAt,
        ingestStatus: row.status,
        error: row.error,
      })),
    });
  }, []);

  const loadSessions = useCallback(async () => {
    const res = await fetch("/api/sessions");
    if (!res.ok) throw new Error(await readApiError(res));
    dispatch({ type: "SESSIONS_SET", sessions: await res.json() });
  }, []);

  const hydrateSession = useCallback(async (sessionId) => {
    const res = await fetch(`/api/sessions/${sessionId}`);
    if (!res.ok) throw new Error(await readApiError(res));
    const detail = await res.json();
    dispatch({
      type: "SESSION_LOADED",
      sessionId,
      messages: mapServerMessages(detail.messages ?? []),
    });
    await loadSessionDocuments(sessionId);
  }, [loadSessionDocuments]);

  const bootstrapSessions = useCallback(async () => {
    await loadSessions();
    const listed = (await (await fetch("/api/sessions")).json());
    let sessionId = readSessionId();
    if (!sessionId || !listed.some(row => row.id === sessionId)) {
      const created = await fetch("/api/sessions", { method: "POST" });
      if (!created.ok) throw new Error(await readApiError(created));
      sessionId = (await created.json()).id;
      writeSessionId(sessionId);
      await loadSessions();
    }
    dispatch({ type: "SESSION_ID_SET", sessionId });
    await hydrateSession(sessionId);
  }, [hydrateSession, loadSessions]);

  useEffect(() => {
    bootstrapSessions().catch(err => showToast(err?.message ?? String(err)));
  }, [bootstrapSessions]);

  const loadDocs = useCallback(() => {
    const sessionId = stateRef.current?.sessionId;
    if (!sessionId) return Promise.resolve();
    return loadSessionDocuments(sessionId).catch(err => showToast(err?.message ?? String(err)));
  }, [loadSessionDocuments]);

  const selectSession = useCallback(async (sessionId) => {
    writeSessionId(sessionId);
    dispatch({ type: "SESSION_ID_SET", sessionId });
    try {
      await hydrateSession(sessionId);
    } catch (err) {
      showToast(err?.message ?? String(err));
    }
  }, [hydrateSession]);

  const createNewSession = useCallback(async () => {
    try {
      const res = await fetch("/api/sessions", { method: "POST" });
      if (!res.ok) throw new Error(await readApiError(res));
      const { id } = await res.json();
      writeSessionId(id);
      dispatch({ type: "SESSION_ID_SET", sessionId: id });
      dispatch({ type: "SESSION_LOADED", sessionId: id, messages: [] });
      dispatch({ type: "DOCS_LOADED", docs: [] });
      await loadSessions();
    } catch (err) {
      showToast(err?.message ?? String(err));
    }
  }, [loadSessions]);

  useEffect(() => { stateRef.current = state; });

  useEffect(() => {
    const timers = toastTimers.current;
    return () => {
      timers.forEach(clearTimeout);
      if (revealTimer.current) clearInterval(revealTimer.current);
      if (announceState.current.timer) clearTimeout(announceState.current.timer);
      sendCtrl.current?.abort();
    };
  }, []);

  useEffect(() => {
    const normalize = () => {
      const parsed = parseHash(location.hash);
      if (parsed.staleBookmark && location.hash !== "#/") location.hash = "#/";
    };
    normalize();
    window.addEventListener("hashchange", normalize);
    return () => window.removeEventListener("hashchange", normalize);
  }, []);

  const patchMsg = (id, fn) => dispatch({ type: "MSG_PATCHED", id, patch: fn });

  // ---- M-02 document drop / upload (spec §7.2, §8.1) ----------------------

  // One message per drop event, one row per file. Batch POST to the session
  // documents API; per-file ready/failed comes from the response body.
  async function uploadFiles(fileList) {
    const sessionId = stateRef.current?.sessionId;
    if (!sessionId) {
      showToast("Chat session is still starting — try again in a moment.");
      return;
    }
    const files = [...fileList].slice(0, 5);
    if (files.length === 0) return;
    if (fileList.length > 5) showToast("Only five documents are allowed per chat.");

    const msgId = uid();
    const msg = {
      id: msgId,
      kind: "docs",
      at: Date.now(),
      files: files.map(f => ({
        id: uid(), name: f.name, size: f.size, status: "processing", error: null, chunks: null, injectionFindings: [],
      })),
      note: null,
    };
    dispatch({ type: "MSG_APPENDED", msgs: [msg] });
    dispatch({ type: "UPLOADING_SET", value: true });

    const patchRow = (rowId, fields) => patchMsg(msgId, m => ({
      ...m,
      files: m.files.map(f => (f.id === rowId ? { ...f, ...fields } : f)),
    }));

    let ready = 0;
    const failures = [];
    try {
      const fd = new FormData();
      for (const file of files) fd.append("files", file);
      const res = await fetch(`/api/sessions/${sessionId}/documents`, { method: "POST", body: fd });
      if (!res.ok) throw new Error(await readApiError(res));
      const payload = await res.json();
      const byName = new Map((payload.documents ?? []).map(row => [row.name, row]));
      for (const row of msg.files) {
        const result = byName.get(row.name);
        if (!result) {
          patchRow(row.id, { status: "failed", error: "No upload result returned" });
          failures.push({ name: row.name, reason: "No upload result returned" });
          continue;
        }
        const status = result.status ?? (result.error ? "failed" : "ready");
        patchRow(row.id, {
          status,
          error: result.error ?? null,
          chunks: result.chunks ?? null,
          injectionFindings: result.injectionFindings ?? [],
          docId: result.id ?? null,
        });
        if (status === "ready") ready++;
        else failures.push({ name: row.name, reason: result.error ?? status });
      }
    } catch (err) {
      const reason = err?.message ?? String(err);
      for (const row of msg.files) patchRow(row.id, { status: "failed", error: reason });
      failures.push(...msg.files.map(row => ({ name: row.name, reason })));
    }
    dispatch({ type: "UPLOADING_SET", value: false });
    await loadDocs();
    if (ready > 0) announce(ready === 1 ? "1 document added" : `${ready} documents added`);
    for (const f of failures) announce(`${f.name} failed: ${f.reason}`);
  }

  // ---- M-03 ask flow: send semantics unchanged (POST /api/chat SSE) -------

  const patchLastAssistant = fn => {
    for (let i = msgs.length - 1; i >= 0; i--) {
      if (msgs[i].kind === "assistant") return patchMsg(msgs[i].id, fn);
    }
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

  function startReveal(msgId) {
    if (revealTimer.current) return;
    revealTimer.current = setInterval(() => {
      if (revealQueue.current.length === 0) {
        stopReveal();
        finishRevealIfDone();
        return;
      }
      const word = revealQueue.current.shift();
      patchMsg(msgId, m => ({ ...m, content: (m.content ?? "") + word }));
    }, 25);
  }

  function enqueueToken(msgId, text) {
    if (!text) return;
    partial.current = true;
    revealQueue.current.push(...(text.match(/\S+\s*/g) ?? [text]));
    startReveal(msgId);
  }

  function sendError(msgId, message) {
    stopReveal();
    revealQueue.current = [];
    dispatch({ type: "BUSY_SET", value: false });
    sending.current = false;
    if (partial.current) {
      // The answer produced text before failing: keep it with a "stopped"
      // marker; the error becomes the M-08c message that follows.
      patchMsg(msgId, m => ({ ...m, stopped: true }));
    } else {
      dispatch({ type: "MSG_REMOVED", id: msgId });
    }
    dispatch({
      type: "MSG_APPENDED",
      msgs: [{ id: uid(), kind: "system", variant: "error", text: message, recover: "send", at: Date.now() }],
    });
    dispatch({ type: "SEND_FAILED_SET", body: lastSendBody.current });
  }

  const lastSendBody = useRef(null);
  const partial = useRef(false);

  function isReportIntent(message) {
    return /\b(compare|report|synthesiz|analyze difference|analyse difference)\b/i.test(message);
  }

  async function doReport(message) {
    const sessionId = state.sessionId;
    const reportMsgId = uid();
    dispatch({ type: "BUSY_SET", value: true });
    dispatch({
      type: "MSG_APPENDED",
      msgs: [
        { id: uid(), kind: "user", text: message, at: Date.now() },
        {
          id: reportMsgId,
          kind: "report",
          stages: [],
          markdown: "",
          reportId: null,
          busy: true,
          error: null,
          at: Date.now(),
        },
      ],
    });
    announce("DocAI is writing a report");
    const ctrl = new AbortController();
    sendCtrl.current = ctrl;
    try {
      const res = await fetch(`/api/sessions/${sessionId}/report`, {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ message, messageId: reportMsgId }),
        signal: ctrl.signal,
      });
      if (!res.ok) throw new Error(await readApiError(res));
      await readSse(res, ev => {
        if (ev.type === "stage") {
          patchMsg(reportMsgId, m => ({
            ...m,
            stages: [...m.stages, { stage: ev.stage, complete: ev.complete }],
          }));
        }
        if (ev.type === "done") {
          patchMsg(reportMsgId, m => ({
            ...m,
            busy: false,
            markdown: ev.markdown,
            reportId: ev.reportId ?? m.reportId,
          }));
        }
        if (ev.type === "error") {
          patchMsg(reportMsgId, m => ({ ...m, busy: false, error: ev.message }));
        }
      });
    } catch (err) {
      if (!ctrl.signal.aborted) {
        patchMsg(reportMsgId, m => ({ ...m, busy: false, error: err?.message ?? String(err) }));
      }
    } finally {
      sendCtrl.current = null;
      dispatch({ type: "BUSY_SET", value: false });
    }
  }

  async function doSend(message, documentIds) {
    const sessionId = state.sessionId;
    sending.current = true;
    partial.current = false;
    stopReveal();
    revealQueue.current = [];
    streamDone.current = false;
    lastSendBody.current = { message, documentIds };
    const assistantId = uid();
    dispatch({ type: "BUSY_SET", value: true });
    dispatch({
      type: "MSG_APPENDED",
      msgs: [
        { id: uid(), kind: "user", text: message, at: Date.now() },
        { id: assistantId, kind: "assistant", content: "", trace: null, stats: null, stopped: false, at: Date.now() },
      ],
    });
    announce("DocAI is answering");
    const ctrl = new AbortController();
    sendCtrl.current = ctrl;
    const body = { sessionId, message };
    if (documentIds && documentIds.length > 0) body.documentIds = documentIds;
    try {
      const res = await fetch("/api/chat", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body),
        signal: ctrl.signal,
      });
      if (res.status === 409) {
        const payload = await res.json().catch(() => ({}));
        if (payload.intent === "report") {
          dispatch({ type: "MSG_REMOVED", id: assistantId });
          sending.current = false;
          dispatch({ type: "BUSY_SET", value: false });
          await doReport(message);
          return;
        }
      }
      if (!res.ok) throw new Error(await readApiError(res));
      if (!res.body) throw new Error("Chat response has no body");
      await readSse(res, ev => {
        if (ev.type === "token") enqueueToken(assistantId, ev.text);
        if (ev.type === "trace") patchMsg(assistantId, m => ({ ...m, trace: ev }));
        if (ev.type === "done") patchMsg(assistantId, m => ({ ...m, stats: ev }));
        if (ev.type === "error") sendError(assistantId, ev.message);
      });
      streamDone.current = true;
      if (revealQueue.current.length === 0) {
        stopReveal();
        sending.current = false;
        dispatch({ type: "BUSY_SET", value: false });
      }
    } catch (err) {
      if (ctrl.signal.aborted) {
        // Stop: keep the partial answer with a "stopped" marker, no error.
        stopReveal();
        revealQueue.current = [];
        streamDone.current = true;
        sending.current = false;
        dispatch({ type: "BUSY_SET", value: false });
        patchMsg(assistantId, m => ({ ...m, stopped: true }));
        return;
      }
      sendError(assistantId, err?.message ?? String(err));
    } finally {
      sendCtrl.current = null;
    }
  }

  async function send(e) {
    e?.preventDefault?.();
    if (sending.current || state.uploading) return;
    const message = state.input.trim();
    if (!message) {
      dispatch({ type: "ANNOUNCE", text: "Type a message first" });
      return;
    }
    dispatch({ type: "INPUT_SET", value: "" });
    partial.current = false;
    const documentIds = state.scope.mode === "custom" ? state.scope.ids : undefined;
    if (isReportIntent(message)) {
      await doReport(message);
      return;
    }
    await doSend(message, documentIds);
  }

  // M-08c Try again: re-send the exact failed body.
  function retrySend() {
    const body = state.lastFailedSend;
    if (!body || sending.current || state.uploading) return;
    dispatch({ type: "SEND_FAILED_SET", body: null });
    doSend(body.message, body.documentIds);
  }

  // Stop: aborts the in-flight chat fetch; the reveal pump drains and the
  // partial answer keeps a "stopped" marker.
  function stopStream() {
    sendCtrl.current?.abort();
  }

  // ---- Evidence drawer (kept wiring; component renamed per spec §2) -------

  async function openChunks(doc, focusText = null, score = null) {
    // The old code dispatched a duplicate `type` key, which made
    // action.type "chunks" and silently skipped the DRAWER_OPEN case — the
    // drawer could never open. drawerType is the payload kind.
    dispatch({ type: "DRAWER_OPEN", drawerType: "chunks", payload: { id: doc.id, name: doc.name, loading: true, chunks: [], totalChunks: doc.chunks ?? 0, error: null, focusIndex: null, score } });
    try {
      const res = await fetch(`/api/docs/${doc.id}/chunks`);
      if (!res.ok) throw new Error(await readApiError(res));
      const data = await res.json();
      // T-25: an evidence source's text IS the chunk text verbatim, so an
      // exact match resolves which chunk to focus (null when not found).
      const found = focusText ? (data.chunks ?? []).findIndex(c => c.text === focusText) : -1;
      dispatch({ type: "DRAWER_PATCH", payload: { id: doc.id, name: doc.name, ...data, loading: false, error: null, focusIndex: found >= 0 ? found : null, score } });
    } catch (err) {
      const message = err?.message ?? String(err);
      dispatch({ type: "DRAWER_PATCH", payload: { id: doc.id, name: doc.name, loading: false, chunks: [], totalChunks: doc.chunks ?? 0, error: message, focusIndex: null, score } });
      showToast(message);
    }
  }

  function inspectDoc(doc) {
    openChunks(doc);
  }

  // T-25: open the drawer focused on a trace source. The trace's
  // SourceReference carries only { doc, score, text }, so the doc is resolved
  // by name against the loaded docs list.
  function openEvidence(source) {
    const excerpt = source.text ?? source.excerpt;
    const doc = source.docId
      ? state.docs.find(d => d.id === source.docId)
      : state.docs.find(d => d.name === source.doc);
    if (!doc) {
      showToast(`Source document "${source.doc}" is no longer available.`);
      return;
    }
    if (typeof source.chunkIndex === "number") {
      openChunkByIndex(doc.id, doc.name, source.chunkIndex);
      return;
    }
    openChunks(doc, excerpt, source.score);
  }

  // T-28: deliverable references carry the chunk index directly (unlike the
  // Ask trace's text match), so the drawer can focus by index.
  async function openChunkByIndex(docId, docName, chunkIndex) {
    dispatch({ type: "DRAWER_OPEN", drawerType: "chunks", payload: { id: docId, name: docName, loading: true, chunks: [], totalChunks: 0, error: null, focusIndex: chunkIndex, score: null } });
    try {
      const res = await fetch(`/api/docs/${docId}/chunks`);
      if (!res.ok) throw new Error(await readApiError(res));
      const data = await res.json();
      dispatch({ type: "DRAWER_PATCH", payload: { id: docId, name: docName, ...data, loading: false, error: null, focusIndex: chunkIndex, score: null } });
    } catch (err) {
      const message = err?.message ?? String(err);
      dispatch({ type: "DRAWER_PATCH", payload: { id: docId, name: docName, loading: false, chunks: [], totalChunks: 0, error: message, focusIndex: null, score: null } });
      showToast(message);
    }
  }

  async function removeDoc(id) {
    try {
      const res = await fetch(`/api/docs/${id}`, { method: "DELETE" });
      if (!res.ok) throw new Error(await readApiError(res));
      dispatch({ type: "DOC_REMOVED", docId: id });
      loadDocs();
    } catch (err) {
      showToast(err?.message ?? String(err));
    }
  }

  const setInput = useCallback(value => dispatch({ type: "INPUT_SET", value }), []);
  const closeDrawer = useCallback(() => dispatch({ type: "DRAWER_CLOSE" }), []);
  const setScopeAll = useCallback(() => dispatch({ type: "SCOPE_ALL" }), []);
  const toggleScopeDoc = useCallback(docId => dispatch({ type: "SCOPE_TOGGLE", docId }), []);

  function setRailOpen(open) {
    dispatch({ type: "RAIL_SET", open });
    writeRailOpen(open);
  }

  return {
    state, msgs, bottom,
    showToast, dismissToast, announce, loadDocs, loadSessions,
    selectSession, createNewSession,
    uploadFiles, removeDoc, inspectDoc, closeDrawer, openChunkByIndex, openEvidence,
    send, retrySend, stopStream, setInput,
    setScopeAll, toggleScopeDoc, setRailOpen,
  };
}
