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
  const planning = useRef(false); // T-35 fast path: a plan creation is in flight
  const sendCtrl = useRef(null);
  const toastId = useRef(0);
  const toastTimers = useRef(new Map());
  const revealQueue = useRef([]);
  const revealTimer = useRef(null);
  const streamDone = useRef(false);
  const announceState = useRef({ last: 0, timer: null, pending: null });
  const stateRef = useRef(null);          // latest state for event-handler closures
  const runStreams = useRef(new Map());   // runId -> { ctrl, attempts, resubscribe }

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

  // Rail Runs section: GET /api/runs, newest first, capped at 8 (spec §4.1).
  const loadRuns = useCallback(() => fetch("/api/runs")
    .then(async r => {
      if (!r.ok) throw new Error(await readApiError(r));
      dispatch({ type: "RUNS_SET", runs: await r.json() });
    })
    .catch(err => showToast(err?.message ?? String(err))), []);
  useEffect(() => { loadRuns(); }, [loadRuns]);

  // M-08b restore: on load with in-flight runs, tell the user and offer
  // reattachment. Stream rehydration from persisted server messages is NOT
  // built in this phase (KI-08) — the stream starts empty and this message
  // is the honest restore surface.
  useEffect(() => {
    let cancelled = false;
    (async () => {
      try {
        const res = await fetch("/api/runs?status=running");
        if (!res.ok) return;
        const running = await res.json();
        if (!cancelled && running.length > 0) {
          dispatch({
            type: "MSG_APPENDED",
            msgs: [{
              id: uid(), kind: "system", variant: "restore", at: Date.now(),
              runs: running.map(r => ({ id: r.id, status: r.status })),
            }],
          });
        }
      } catch { /* the rail fetch failure toast covers a dead API */ }
    })();
    return () => { cancelled = true; };
  }, []);

  useEffect(() => { stateRef.current = state; });

  useEffect(() => {
    const timers = toastTimers.current;
    return () => {
      timers.forEach(clearTimeout);
      if (revealTimer.current) clearInterval(revealTimer.current);
      if (announceState.current.timer) clearTimeout(announceState.current.timer);
      sendCtrl.current?.abort();
      runStreams.current.forEach(e => e.ctrl.abort());
    };
  }, []);

  // Legacy hashes (#/ask, #/delegate, #/review/:id) redirect to #/ — a stale
  // bookmark must never dead-end (spec §2).
  useEffect(() => {
    const normalize = () => {
      const parsed = parseHash(location.hash);
      if (parsed.legacy && location.hash !== "#/") location.hash = "#/";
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
    if (sending.current || planning.current || state.uploading) return;
    const message = state.input.trim();
    if (!message) {
      dispatch({ type: "ANNOUNCE", text: "Type a message first" });
      return;
    }
    dispatch({ type: "INPUT_SET", value: "" });
    partial.current = false;
    const documentIds = state.scope.mode === "custom" ? state.scope.ids : undefined;
    // Fast path (spec §7.4): the "Plan a run" toggle changes submit semantics —
    // the text goes to the planner, not the chat. Toggle off = normal question.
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
  const setPlanToggle = useCallback(value => dispatch({ type: "PLAN_TOGGLE_SET", value }), []);
  const setScopeAll = useCallback(() => dispatch({ type: "SCOPE_ALL" }), []);
  const toggleScopeDoc = useCallback(docId => dispatch({ type: "SCOPE_TOGGLE", docId }), []);

  function setRailOpen(open) {
    dispatch({ type: "RAIL_SET", open });
    writeRailOpen(open);
  }

  // ---- T-36 run cards (M-05): open by runId, snapshot-then-live SSE, cancel

  function isTerminalRun(run) {
    return ["completed", "failed", "cancelled"].includes(run?.status);
  }

  // Open (or focus) the M-05 card for a run and subscribe its event stream.
  // Called from the rail Runs section and the M-08b restore message; T-35's
  // Approve & run hands off through the same path once it lands (the reducer
  // action is `run/open { runId }` — see workspaceReducer.js).
  function openRun(runId) {
    dispatch({ type: "run/open", runId });
    const existing = stateRef.current?.messages.find(m => m.kind === "run" && m.runId === runId);
    if (existing) {
      // Rail re-click on an open card: scroll it into view and focus it.
      dispatch({ type: "MSG_PATCHED", id: existing.id, patch: m => ({ ...m, focusSeq: (m.focusSeq ?? 0) + 1 }) });
    } else {
      dispatch({ type: "MSG_APPENDED", msgs: [{ id: uid(), kind: "run", runId, focusSeq: 1, at: Date.now() }] });
    }
    startRunStream(runId);
  }

  function startRunStream(runId) {
    const prev = runStreams.current.get(runId);
    if (prev) prev.ctrl.abort();
    const ctrl = new AbortController();
    const entry = { ctrl, attempts: 0, resubscribe: null };
    runStreams.current.set(runId, entry);
    let snapshotSeen = false;
    let terminalSeen = isTerminalRun(entry.lastRun);

    // The REST detail keeps L0 truthful between (and during) reconnects.
    const refreshRun = async () => {
      try {
        const res = await fetch(`/api/runs/${runId}`, { signal: ctrl.signal });
        if (res.status === 404) {
          if (!ctrl.signal.aborted) dispatch({ type: "run/not-found", runId });
          return null;
        }
        if (!res.ok) throw new Error(await readApiError(res));
        const run = await res.json();
        if (!ctrl.signal.aborted) dispatch({ type: "run/set", runId, run });
        entry.lastRun = run;
        return run;
      } catch (err) {
        if (!ctrl.signal.aborted) dispatch({ type: "run/error", runId, error: err?.message ?? String(err) });
        return null;
      }
    };

    const loadDeliverable = async () => {
      try {
        const res = await fetch(`/api/runs/${runId}/deliverable`, { signal: ctrl.signal });
        if (!res.ok) return; // 404 until the consolidator lands it
        const data = await res.json();
        if (!ctrl.signal.aborted) dispatch({
          type: "run/deliverable",
          runId,
          deliverable: {
            title: data.title,
            content: data.content,
            references: data.references ?? [],
            verification: data.verification ?? null,
          },
        });
      } catch {
        // deliverable stays hidden; the run itself stays auditable
      }
    };

    // For a terminal run the snapshot replay is the whole story; once the
    // marker has passed and the terminal state is confirmed, a short grace
    // window catches straggler events (deliverable consolidation race) and
    // then the subscription closes.
    const maybeClose = () => {
      if (!snapshotSeen || !terminalSeen || ctrl.signal.aborted) return;
      setTimeout(() => ctrl.abort(), 3000);
    };

    const scheduleReconnect = () => {
      if (ctrl.signal.aborted) return;
      entry.attempts += 1;
      dispatch({ type: "run/reconnecting", runId, value: true });
      // Backoff grows with the attempt count; the REST snapshot keeps the
      // card truthful in the meantime. After 5 automatic tries the banner's
      // "Retry now" button (retryRunStream) is the path forward.
      if (entry.attempts > 5) return;
      const delay = Math.min(8000, 1000 * entry.attempts);
      setTimeout(async () => {
        if (ctrl.signal.aborted) return;
        const run = await refreshRun();
        if (isTerminalRun(run)) {
          dispatch({ type: "run/reconnecting", runId, value: false });
          return;
        }
        entry.resubscribe();
      }, delay);
    };

    const subscribe = async () => {
      if (ctrl.signal.aborted) return;
      dispatch({ type: "run/reconnecting", runId, value: false });
      try {
        const res = await fetch(`/api/runs/${runId}/events`, { signal: ctrl.signal, headers: { Accept: "text/event-stream" } });
        if (res.status === 404) { dispatch({ type: "run/not-found", runId }); return; }
        if (!res.ok) throw new Error(await readApiError(res));
        if (!res.body) throw new Error("Run event stream has no body");
        await readSse(res, ev => {
          if (ctrl.signal.aborted) return;
          if (ev.type === "snapshot.complete") {
            snapshotSeen = true;
            maybeClose();
            return; // frame boundary, not content
          }
          if (ev.type === "error") {
            dispatch({ type: "run/error", runId, error: ev.message ?? "Event stream error" });
            return;
          }
          dispatch({ type: "run/event", envelope: ev });
          if (ev.type === "run.started") { terminalSeen = false; loadRuns(); }
          if (ev.type === "run.completed") {
            terminalSeen = true;
            dispatch({ type: "ALERT", text: "Run completed, report ready" });
            refreshRun(); loadDeliverable(); loadRuns(); maybeClose();
          }
          if (ev.type === "run.failed") {
            terminalSeen = true;
            dispatch({ type: "ALERT", text: `Run failed: ${(ev.payload?.error ?? "unknown error").split("\n")[0]}` });
            refreshRun(); loadRuns(); maybeClose();
          }
          if (ev.type === "run.cancelled") {
            terminalSeen = true;
            dispatch({ type: "ANNOUNCE", text: "Run cancelled" });
            refreshRun(); loadRuns(); maybeClose();
          }
          if (ev.type === "deliverable") loadDeliverable();
        });
        // Clean stream end without a terminal event: settle with REST truth,
        // then reconnect if the run is still going.
        if (!ctrl.signal.aborted) {
          const run = await refreshRun();
          if (isTerminalRun(run)) {
            terminalSeen = true;
            dispatch({ type: "run/reconnecting", runId, value: false });
          } else {
            scheduleReconnect();
          }
        }
      } catch {
        if (!ctrl.signal.aborted) scheduleReconnect();
      }
    };
    entry.resubscribe = subscribe;

    (async () => {
      const run = await refreshRun();
      terminalSeen = isTerminalRun(run);
      if (run?.status === "completed") loadDeliverable();
      await subscribe();
    })();
  }

  // "Retry now" on the reconnecting banner: reset the backoff and resubscribe.
  function retryRunStream(runId) {
    const entry = runStreams.current.get(runId);
    if (!entry) { startRunStream(runId); return; }
    entry.attempts = 0;
    entry.resubscribe?.();
  }

  // Inline cancel (the two-step confirm lives in the card). D-19: the
  // backend CAS keeps a second cancel — or a cancel of a terminal run — at
  // 409; the card surfaces the message without breaking. On success the
  // run.cancelled event settles the card exactly once.
  async function runCancel(runId) {
    let note = null;
    try {
      const res = await fetch(`/api/runs/${runId}/cancel`, { method: "POST" });
      if (!res.ok) note = await readApiError(res);
    } catch (err) {
      note = err?.message ?? String(err);
    }
    if (note) {
      dispatch({ type: "run/cancel-note", runId, note });
      // The run may have finished between the press and the call — show the
      // actual terminal state instead of stale running rows.
      try {
        const res = await fetch(`/api/runs/${runId}`);
        if (res.ok) dispatch({ type: "run/set", runId, run: await res.json() });
      } catch { /* the note carries the failure */ }
    }
    loadRuns();
  }

  // M-08b restore: re-attach the M-05 card for a run in flight from a
  // previous visit (snapshot-then-live replay rebuilds the timeline).
  function reattachRun(runId) {
    openRun(runId);
  }

  // ---- T-26 delegate slice (kept for T-35; the view is deleted but the
  // tested plan-state transitions and the approve-gate walk survive) ----------

  const setDelegateTask = useCallback(value => dispatch({ type: "DELEGATE_TASK_SET", value }), []);
  const toggleDelegateScope = useCallback(docId => dispatch({ type: "DELEGATE_SCOPE_TOGGLE", docId }), []);
  const editStep = useCallback((stepId, instruction) =>
    dispatch({ type: "DELEGATE_STEP_EDIT", stepId, instruction }), []);
  const addStep = useCallback(() => dispatch({ type: "DELEGATE_STEP_ADD" }), []);
  const deleteStep = useCallback(stepId => dispatch({ type: "DELEGATE_STEP_DELETE", stepId }), []);
  const moveStep = useCallback((stepId, dir) => dispatch({ type: "DELEGATE_STEP_MOVE", stepId, dir }), []);

  async function createPlan(text, scope) {
    if (!text.trim()) return;
    dispatch({ type: "DELEGATE_STATUS_SET", status: "submitting" });
    try {
      const res = await fetch("/api/tasks", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify({ task: text, documentIds: scope.length ? scope : undefined }),
      });
      if (!res.ok) throw new Error(await readApiError(res));
      const data = await res.json();
      dispatch({ type: "DELEGATE_PLAN_SET", planId: data.planId, plan: data.plan });
    } catch (err) {
      const message = err?.message ?? String(err);
      dispatch({ type: "DELEGATE_STATUS_SET", status: "error", error: message });
      showToast(message);
    }
  }

  function submitPlan() {
    if (state.delegate.status === "submitting") return;
    createPlan(state.delegate.taskText, state.delegate.scope);
  }

  function regeneratePlan() {
    if (state.delegate.status === "submitting") return;
    createPlan(state.delegate.taskText, state.delegate.scope);
  }

  // Approve & run: walk the plan through Draft -> awaiting_approval ->
  // approved, then POST /api/plans/{id}/runs. A 409 at submit/approve may
  // mean the plan is already past that stage, so it is non-fatal and the run
  // call decides; a 409 from the run itself is surfaced as a visible
  // approval-pending state (backend approval wiring is live since T-13).
  // The M-04 card that calls this is T-35; the walk itself is unchanged.
  async function approveAndRun() {
    const { planId, status } = state.delegate;
    if (!planId || status === "submitting") return;
    dispatch({ type: "DELEGATE_STATUS_SET", status: "submitting" });
    try {
      const nonFatal = async path => {
        const res = await fetch(path, { method: "POST" });
        if (res.ok) return;
        const message = await readApiError(res);
        if (res.status === 409) return message;
        throw new Error(message);
      };
      await nonFatal(`/api/plans/${planId}/submit`);
      await nonFatal(`/api/plans/${planId}/approve`);
      const runRes = await fetch(`/api/plans/${planId}/runs`, { method: "POST" });
      const submittedAt = new Date().toISOString();
      if (!runRes.ok) {
        const notice = `Approval is pending — ${await readApiError(runRes)}`;
        dispatch({ type: "DELEGATE_RUN_RESULT", submittedAt, runNotice: notice });
        showToast(notice);
        return;
      }
      const { runId: startedRunId } = await runRes.json();
      dispatch({ type: "DELEGATE_RUN_RESULT", submittedAt, runId: startedRunId });
      loadRuns();
    } catch (err) {
      const message = err?.message ?? String(err);
      dispatch({ type: "DELEGATE_STATUS_SET", status: "error", error: message });
      showToast(message);
    }
  }

  // ---- T-35 plan cards (M-04): the delegate walk, inline in the stream ------

  // Fast path: "Plan a run" submit → POST /api/tasks with the current document
  // scope, appending the M-01 task variant and the planning card to the stream.
  // carryEdits (regenerate only): instruction edits from the superseded card,
  // preserved where the planner reuses the same step id (best effort).
  async function sendPlan(message, documentIds, carryEdits) {
    if (planning.current) return;
    planning.current = true;
    dispatch({ type: "plan/planning", value: true });
    const planMsgId = uid();
    const scopeDocIds = documentIds && documentIds.length > 0 ? documentIds : null; // null = all documents
    dispatch({
      type: "MSG_APPENDED",
      msgs: [
        { id: uid(), kind: "user", text: message, task: true, at: Date.now() },
        { id: planMsgId, kind: "plan", at: Date.now() },
      ],
    });
    dispatch({ type: "plan/append", msgId: planMsgId, taskText: message, scopeDocIds, carryEdits });
    try {
      const body = { task: message };
      if (scopeDocIds) body.documentIds = scopeDocIds;
      const res = await fetch("/api/tasks", {
        method: "POST",
        headers: { "Content-Type": "application/json" },
        body: JSON.stringify(body),
      });
      if (!res.ok) throw new Error(await readApiError(res));
      const data = await res.json();
      dispatch({ type: "plan/ready", msgId: planMsgId, planId: data.planId, plan: data.plan });
      announce(`Plan ready: ${data.plan?.steps?.length ?? 0} steps`);
    } catch (err) {
      dispatch({ type: "plan/failed", msgId: planMsgId, error: err?.message ?? String(err) });
    } finally {
      planning.current = false;
      dispatch({ type: "plan/planning", value: false });
    }
  }

  // Regenerate: re-POST /api/tasks with the same captured brief and scope. The
  // result is a new M-04 card appended below; the old card collapses to its
  // superseded state. The new card starts from the old card's local edits.
  async function regeneratePlanCard(msgId) {
    const card = state.plans[msgId];
    if (!card || card.superseded || card.status === "submitting" || card.status === "planning") return;
    dispatch({ type: "plan/supersede", msgId });
    await sendPlan(card.taskText, card.scopeDocIds, card.edits);
  }

  // Approve & run: walk the plan through Draft -> awaiting_approval ->
  // approved, then POST /api/plans/{id}/runs — the unchanged three-call gate
  // (D-07). A 409 at submit/approve may mean the plan is already past that
  // stage, so it is non-fatal and the run call decides; a 409 from the run
  // itself surfaces as the card's visible approval-pending state.
  async function approveAndRunCard(msgId) {
    const card = state.plans[msgId];
    if (!card?.planId || card.status !== "proposed") return;
    dispatch({ type: "plan/approve-start", msgId });
    try {
      const nonFatal = async path => {
        const res = await fetch(path, { method: "POST" });
        if (res.ok) return;
        const message = await readApiError(res);
        if (res.status === 409) return message;
        throw new Error(message);
      };
      await nonFatal(`/api/plans/${card.planId}/submit`);
      await nonFatal(`/api/plans/${card.planId}/approve`);
      announce("Plan approved");
      const runRes = await fetch(`/api/plans/${card.planId}/runs`, { method: "POST" });
      const submittedAt = new Date().toISOString();
      if (!runRes.ok) {
        const notice = `Approval is pending — ${await readApiError(runRes)}`;
        dispatch({ type: "plan/run-result", msgId, submittedAt, runNotice: notice });
        announce(notice);
        return;
      }
      const { runId } = await runRes.json();
      dispatch({
        type: "plan/run-started",
        msgId,
        runId,
        submittedAt,
        // Run-start handoff (the T-36 contract, spec §7.5): a minimal
        // kind:"run" placeholder line lands in the stream carrying the runId
        // and the plan linkage; T-36 replaces this message's render with the
        // live M-05 card and resolves the frozen plan/scope via
        // state.plans[msgId] (plans keyed by message id, not run id).
        runMsg: { id: uid(), kind: "run", runId, planId: card.planId, planMsgId: msgId, goal: card.plan?.goal ?? card.taskText, at: Date.now() },
      });
      announce("Run started");
      loadRuns();
    } catch (err) {
      const message = err?.message ?? String(err);
      dispatch({ type: "plan/run-result", msgId, runNotice: message });
      announce(message);
    }
  }

  // Discard: POST discard, the card settles discarded, and the composer
  // refocuses with the M-08d hint note (spec §7.4).
  async function discardPlanCard(msgId) {
    const card = state.plans[msgId];
    if (!card?.planId || card.superseded || card.status !== "proposed") return;
    try {
      const res = await fetch(`/api/plans/${card.planId}/discard`, { method: "POST" });
      if (!res.ok) throw new Error(await readApiError(res));
    } catch (err) {
      // 409 (e.g. already approved): the card stays editable and says why.
      dispatch({ type: "plan/run-result", msgId, error: err?.message ?? String(err) });
      return;
    }
    dispatch({ type: "plan/discard", msgId });
    announce("Plan discarded");
    dispatch({
      type: "MSG_APPENDED",
      msgs: [{ id: uid(), kind: "system", variant: "note", text: "Plan discarded. Describe the task again, or ask another question.", at: Date.now() }],
    });
    document.getElementById("composer-message")?.focus();
  }

  const editPlanStep = useCallback((msgId, stepId, instruction) =>
    dispatch({ type: "plan/edit", msgId, stepId, instruction }), []);
  const addPlanStep = useCallback(msgId => dispatch({ type: "plan/step-add", msgId }), []);
  const deletePlanStep = useCallback((msgId, stepId) => dispatch({ type: "plan/step-delete", msgId, stepId }), []);
  const movePlanStep = useCallback((msgId, stepId, dir) => dispatch({ type: "plan/step-move", msgId, stepId, dir }), []);

  // T-27 run monitor machinery (kept for T-36). Returns the stream's
  // AbortController cleanup for the caller's effect. The snapshot-then-live
  // replay makes a reload mid-run safe: the timeline is rebuilt from the
  // snapshot before live events resume (the derivations fold both).
  function monitorRun(runId) {
    dispatch({ type: "REVIEW_OPEN", runId });
    const ctrl = new AbortController();
    const refreshRun = async () => {
      try {
        const res = await fetch(`/api/runs/${runId}`, { signal: ctrl.signal });
        if (res.status === 404) {
          if (!ctrl.signal.aborted) dispatch({ type: "REVIEW_NOT_FOUND", runId });
          return;
        }
        if (!res.ok) throw new Error(await readApiError(res));
        const run = await res.json();
        if (!ctrl.signal.aborted) dispatch({ type: "REVIEW_RUN_SET", runId, run });
      } catch (err) {
        if (!ctrl.signal.aborted) dispatch({ type: "REVIEW_ERROR", runId, error: err?.message ?? String(err) });
      }
    };
    const loadDeliverable = async () => {
      try {
        const res = await fetch(`/api/runs/${runId}/deliverable`, { signal: ctrl.signal });
        if (!res.ok) return; // 404: consolidation has not produced one yet
        const data = await res.json();
        if (!ctrl.signal.aborted) dispatch({
          type: "REVIEW_DELIVERABLE_SET",
          runId,
          deliverable: {
            title: data.title,
            content: data.content,
            references: data.references ?? [],
            verification: data.verification ?? null,
          },
        });
      } catch {
        // deliverable stays hidden; the run itself stays auditable
      }
    };

    refreshRun();
    if (!ctrl.signal.aborted) {
      fetch(`/api/runs/${runId}/deliverable`, { signal: ctrl.signal })
        .then(res => (res.ok ? res.json() : null))
        .then(data => {
          if (data && !ctrl.signal.aborted) dispatch({
            type: "REVIEW_DELIVERABLE_SET",
            runId,
            deliverable: {
              title: data.title,
              content: data.content,
              references: data.references ?? [],
              verification: data.verification ?? null,
            },
          });
        })
        .catch(() => {});
    }

    (async () => {
      try {
        const res = await fetch(`/api/runs/${runId}/events`, { signal: ctrl.signal, headers: { Accept: "text/event-stream" } });
        if (res.status === 404) return;
        if (!res.ok) throw new Error(await readApiError(res));
        if (!res.body) throw new Error("Run event stream has no body");
        await readSse(res, ev => {
          if (ctrl.signal.aborted) return;
          if (ev.type === "snapshot.complete") return;
          if (ev.type === "error") {
            const message = ev.message ?? "Event stream error";
            dispatch({ type: "REVIEW_ERROR", runId, error: message });
            showToast(message);
            return;
          }
          dispatch({ type: "REVIEW_EVENT", envelope: ev });
          if (ev.type === "run.completed" || ev.type === "run.failed") refreshRun();
          if (ev.type === "run.completed" || ev.type === "deliverable") loadDeliverable();
        });
      } catch (err) {
        if (!ctrl.signal.aborted) dispatch({ type: "REVIEW_ERROR", runId, error: err?.message ?? String(err) });
      }
    })();

    return () => ctrl.abort();
  }

  // T-28 task-list loader (kept for T-36; the rail uses the plain list).
  const loadReviewTasks = useCallback(async filter => {
    const query = filter && filter !== "all" ? `?status=${encodeURIComponent(filter)}` : "";
    try {
      const res = await fetch(`/api/runs${query}`);
      if (!res.ok) throw new Error(await readApiError(res));
      const tasks = await res.json();
      dispatch({ type: "REVIEW_TASKS_SET", tasks });
    } catch (err) {
      showToast(err?.message ?? String(err));
    }
  }, []);

  function setTaskFilter(filter) {
    dispatch({ type: "REVIEW_TASK_FILTER_SET", filter });
    loadReviewTasks(filter);
  }

  // T-28: copy the deliverable markdown; clipboard permission failures get a
  // visible toast instead of a silent no-op (kept for T-37's deliverable card).
  async function copyDeliverable(content) {
    try {
      await navigator.clipboard.writeText(content);
      showToast("Report markdown copied to clipboard.");
    } catch {
      showToast("Clipboard copy was blocked by the browser — use Export instead.");
    }
  }

  // Cancel with the confirm gate handled by the caller (T-36's run card).
  // Only pending/running runs are cancellable; a 409 means the run already ended.
  async function cancelRun(runId) {
    try {
      const res = await fetch(`/api/runs/${runId}/cancel`, { method: "POST" });
      if (!res.ok) throw new Error(await readApiError(res));
      showToast("Run cancelled.");
    } catch (err) {
      showToast(err?.message ?? String(err));
    }
    try {
      const res = await fetch(`/api/runs/${runId}`);
      if (res.ok) dispatch({ type: "REVIEW_RUN_SET", runId, run: await res.json() });
    } catch { /* stream + toast carry the failure */ }
    loadRuns();
  }

  return {
    state, msgs, bottom,
    showToast, dismissToast, announce, loadDocs, loadRuns, loadSessions,
    selectSession, createNewSession,
    uploadFiles, removeDoc, inspectDoc, closeDrawer, openChunkByIndex, openEvidence,
    send, retrySend, stopStream, setInput,
    setPlanToggle, setScopeAll, toggleScopeDoc, setRailOpen,
    reattachRun,
    // T-36 run cards: open by runId (rail/restore/T-35 handoff), cancel, retry
    openRun, runCancel, retryRunStream,
    // T-35/T-36 carry-over (not rendered by T-34; the slices stay tested):
    setDelegateTask, toggleDelegateScope, submitPlan, regeneratePlan, approveAndRun,
    editStep, addStep, deleteStep, moveStep,
    // T-35 plan cards (M-04, inline in the stream):
    sendPlan, regeneratePlanCard, approveAndRunCard, discardPlanCard,
    editPlanStep, addPlanStep, deletePlanStep, movePlanStep,
    monitorRun, cancelRun, loadReviewTasks, setTaskFilter, copyDeliverable,
  };
}
