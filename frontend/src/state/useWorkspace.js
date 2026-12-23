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

  // T-28: deliverable references carry the chunk index directly (unlike the
  // Ask trace's text match), so the drawer can focus by index.
  async function openChunkByIndex(docId, docName, chunkIndex) {
    dispatch({ type: "DRAWER_OPEN", type: "chunks", payload: { id: docId, name: docName, loading: true, chunks: [], totalChunks: 0, error: null, focusIndex: chunkIndex } });
    try {
      const res = await fetch(`/api/docs/${docId}/chunks`);
      if (!res.ok) throw new Error(await readApiError(res));
      const data = await res.json();
      dispatch({ type: "DRAWER_PATCH", payload: { id: docId, name: docName, ...data, loading: false, error: null, focusIndex: chunkIndex } });
    } catch (err) {
      const message = err?.message ?? String(err);
      dispatch({ type: "DRAWER_PATCH", payload: { id: docId, name: docName, loading: false, chunks: [], totalChunks: 0, error: message, focusIndex: null } });
      showToast(message);
    }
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
  const setReviewTab = useCallback(tab => dispatch({ type: "REVIEW_TAB_SET", tab }), []);

  // T-26 delegate handlers.
  const setDelegateTask = useCallback(value => dispatch({ type: "DELEGATE_TASK_SET", value }), []);
  const toggleScope = useCallback(docId => dispatch({ type: "DELEGATE_SCOPE_TOGGLE", docId }), []);
  const editStep = useCallback((stepId, instruction) =>
    dispatch({ type: "DELEGATE_STEP_EDIT", stepId, instruction }), []);
  const addStep = useCallback(() => dispatch({ type: "DELEGATE_STEP_ADD" }), []);
  const deleteStep = useCallback(stepId => dispatch({ type: "DELEGATE_STEP_DELETE", stepId }), []);
  const moveStep = useCallback((stepId, dir) => dispatch({ type: "DELEGATE_STEP_MOVE", stepId, dir }), []);

  // POST /api/tasks with the brief + scope ([] = all documents). Used by both
  // the initial submit and Regenerate (which re-POSTs the same brief).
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
      setMode("review", startedRunId);
    } catch (err) {
      const message = err?.message ?? String(err);
      dispatch({ type: "DELEGATE_STATUS_SET", status: "error", error: message });
      showToast(message);
    }
  }

  // T-27 run monitor: open a run at #/review/<runId>. Returns the stream's
  // AbortController cleanup for the caller's effect. The snapshot-then-live
  // replay makes a reload mid-run safe: the timeline is rebuilt from the
  // snapshot before live events resume (reviewReducer derivations fold both).
  function monitorRun(runId) {
    dispatch({ type: "REVIEW_OPEN", runId });
    const ctrl = new AbortController();
    const refreshRun = async () => {
      try {
        const res = await fetch(`/api/runs/${runId}`, { signal: ctrl.signal });
        // T-29: an unknown run id (stale deep link) is its own state, not a
        // transient monitor error — the view renders "Task not found".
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
        // T-28: keep the structured parts too — references drive the evidence
        // chips (docId + chunkIndex), verification drives the summary chips.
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
        // Unknown run id: refreshRun already flipped notFound — no noise here.
        if (res.status === 404) return;
        if (!res.ok) throw new Error(await readApiError(res));
        if (!res.body) throw new Error("Run event stream has no body");
        await readSse(res, ev => {
          if (ctrl.signal.aborted) return;
          if (ev.type === "snapshot.complete") return;
          // The hub's failure frame is a bare { type, message } — no runId to
          // guard, so surface it directly instead of going through REVIEW_EVENT.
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

  // T-28 Review task list: GET /api/runs[?status=]. An unknown filter falls
  // back to the unfiltered list; failures surface as a toast so the landing
  // never silently hides runs.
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
  // visible toast instead of a silent no-op.
  async function copyDeliverable(content) {
    try {
      await navigator.clipboard.writeText(content);
      showToast("Report markdown copied to clipboard.");
    } catch {
      showToast("Clipboard copy was blocked by the browser — use Export instead.");
    }
  }

  // Cancel with the confirm gate handled by the caller (ReviewView). Only
  // pending/running runs are cancellable; a 409 means the run already ended.
  async function cancelRun(runId) {
    try {
      const res = await fetch(`/api/runs/${runId}/cancel`, { method: "POST" });
      if (!res.ok) throw new Error(await readApiError(res));
      showToast("Run cancelled.");
    } catch (err) {
      showToast(err?.message ?? String(err));
    }
    // Cancel publishes no event (the DB transition is silent), so the
    // refreshed detail is what flips the header and marks rows skipped.
    try {
      const res = await fetch(`/api/runs/${runId}`);
      if (res.ok) dispatch({ type: "REVIEW_RUN_SET", runId, run: await res.json() });
    } catch { /* stream + toast carry the failure */ }
  }

  return {
    state, activeChat, activeDoc, msgs, bottom,
    showToast, dismissToast, loadDocs,
    upload, selectDoc, removeDoc, inspectDoc, closeDrawer, openChunkByIndex,
    send, setInput,
    setMode, selectReviewTask,
    setDelegateTask, toggleScope, submitPlan, regeneratePlan, approveAndRun,
    editStep, addStep, deleteStep, moveStep,
    loadReviewTasks, setTaskFilter, copyDeliverable, setReviewTab,
    monitorRun, cancelRun,
  };
}
