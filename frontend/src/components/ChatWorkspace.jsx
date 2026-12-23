import { useEffect, useLayoutEffect, useRef, useState } from "react";
import LeftRail from "./LeftRail.jsx";
import Composer from "./Composer.jsx";
import DocumentMessage from "./DocumentMessage.jsx";
import AnswerMessage, { StreamPulse } from "./AnswerMessage.jsx";
import PlanCard from "./PlanCard.jsx"; // T-35: M-04 inline in the stream
import EvidenceDrawer from "./EvidenceDrawer.jsx";
import Toaster from "./Toaster.jsx";
import Timestamp from "./Timestamp.jsx";
import { sessionTitle } from "./format.js";

// Chat-first single-session surface (spec §4, T-34). One route, #/; the
// message stream is the history. Rail (280px, collapsible) and evidence
// drawer (480px overlay) support the chat; neither blocks it. Drop zone:
// the whole chat surface (stream + composer) — the rail's Add documents
// button is the keyboard path, so the veil is aria-hidden.
export default function ChatWorkspace({ ws }) {
  const { state } = ws;
  const msgs = ws.msgs;
  const inputRef = useRef(null);
  const mainRef = useRef(null);
  const bottomRef = ws.bottom;
  const dragDepth = useRef(0);
  const prevLen = useRef(0);
  const delays = useRef(new Map());
  const invalidTimer = useRef(null);
  const [dragOver, setDragOver] = useState(false);
  const [invalidDrop, setInvalidDrop] = useState(false);

  // Composer focus on session start (spec §8.2 — autofocus after the teach).
  useEffect(() => { inputRef.current?.focus(); }, []);

  // inert on the chat surface while the drawer is open (focus trap support).
  useEffect(() => {
    if (mainRef.current) mainRef.current.inert = !!state.drawer;
  }, [state.drawer]);

  // Three-beat entrance applies to newly appended messages; stagger capped
  // at the first 8 of a batch (spec §7). The delay is fixed once per message
  // id so later re-renders never restart the animation.
  useLayoutEffect(() => {
    if (msgs.length > prevLen.current) {
      const appended = msgs.length - prevLen.current;
      for (let k = 0; k < appended; k++) {
        const m = msgs[msgs.length - appended + k];
        delays.current.set(m.id, appended > 1 ? Math.min(k, 7) * 20 : 0);
      }
    }
    prevLen.current = msgs.length;
  }, [msgs.length]);

  useEffect(() => () => clearTimeout(invalidTimer.current), []);

  const hasFiles = e => e.dataTransfer && [...(e.dataTransfer.types ?? [])].includes("Files");
  const onDragEnter = e => {
    if (!hasFiles(e)) return;
    dragDepth.current += 1;
    setDragOver(true);
  };
  const onDragOver = e => { if (hasFiles(e)) e.preventDefault(); };
  const onDragLeave = e => {
    if (!hasFiles(e)) return;
    dragDepth.current -= 1;
    if (dragDepth.current <= 0) { dragDepth.current = 0; setDragOver(false); }
  };
  const onDrop = e => {
    if (!hasFiles(e)) return;
    e.preventDefault();
    dragDepth.current = 0;
    setDragOver(false);
    const files = [...e.dataTransfer.files];
    // Disallowed type: the veil shakes once and the message records the
    // per-file failure with the exact backend copy (spec §8.1).
    if (files.some(f => !/\.(txt|md)$/i.test(f.name))) {
      setInvalidDrop(true);
      clearTimeout(invalidTimer.current);
      invalidTimer.current = setTimeout(() => setInvalidDrop(false), 250);
    }
    if (files.length > 0) ws.uploadFiles(files);
  };

  const streamingMsg = state.busy
    ? [...msgs].reverse().find(m => m.kind === "assistant" && !m.stopped)
    : null;
  const lastAssistantStreaming = streamingMsg?.id;

  const empty = msgs.length === 0;
  const showTeach = empty && state.docs.length === 0;

  return (
    <div className="workspace">
      <a className="skip-link" href="#composer-message"
        onClick={e => { e.preventDefault(); inputRef.current?.focus(); }}>
        Skip to composer
      </a>
      <header className="shell-top">
        <h1>DocAI</h1>
        <span className="session-title">{sessionTitle(msgs)}</span>
        <button
          type="button"
          className="rail-toggle"
          aria-expanded={state.railOpen}
          aria-controls="rail"
          onClick={() => ws.setRailOpen(!state.railOpen)}
        >{state.railOpen ? "Hide rail" : "Show rail"}</button>
      </header>
      <div className="app">
        <div ref={mainRef} className="app-main">
          {state.railOpen && (
            <aside id="rail" className="rail">
              <LeftRail
                docs={state.docs}
                messages={msgs}
                runs={state.runs}
                uploadFiles={ws.uploadFiles}
                removeDoc={ws.removeDoc}
                inspectDoc={ws.inspectDoc}
              />
            </aside>
          )}
          <main
            className="chat-col"
            onDragEnter={onDragEnter}
            onDragOver={onDragOver}
            onDragLeave={onDragLeave}
            onDrop={onDrop}
          >
            {dragOver && (
              <div className={"drop-veil" + (invalidDrop ? " invalid" : "")} aria-hidden="true">
                <p>Drop .txt or .md files to add them</p>
              </div>
            )}
            <div className="chat-surface">
              {showTeach && (
                <div className="teach" role="note">
                  <p>Drop .txt or .md files into this chat to get started, or add documents from the rail.</p>
                  <p>Then ask a question, or turn a task into a plan.</p>
                </div>
              )}
              {!showTeach && empty && <p className="stream-hint">Ask a question to start.</p>}
              <ol className="msgs" aria-label="Conversation">
                {msgs.map(m => (
                  <li key={m.id} className={`msg msg-in msg-${m.kind}`}
                    style={delays.current.get(m.id) > 0 ? { animationDelay: `${delays.current.get(m.id)}ms` } : undefined}>
                    <span className="visually-hidden msg-role">{m.kind === "user" ? "You said" : "DocAI"}</span>
                    <div className="msg-body">
                      {m.kind === "docs" && <DocumentMessage msg={m} />}
                      {m.kind === "assistant" && (
                        <AnswerMessage
                          msg={m}
                          streaming={m.id === lastAssistantStreaming}
                          docs={state.docs}
                          openEvidence={ws.openEvidence}
                        />
                      )}
                      {m.kind === "user" && (
                        m.task
                          // M-01 task variant (fast path): "You asked DocAI to plan:"
                          ? <p className="user-text"><span className="user-task-mark">You asked DocAI to plan:</span> {m.text}</p>
                          : <p className="user-text">{m.text}</p>
                      )}
                      {/* T-35: M-04 plan-proposal card; state lives in ws.state.plans[m.id] */}
                      {m.kind === "plan" && <PlanCard msg={m} ws={ws} docs={state.docs} />}
                      {/* T-35 → T-36 handoff: "Run started" placeholder line; T-36
                          replaces this render with the live M-05 run card (the
                          message carries runId/planId/planMsgId/goal). */}
                      {m.kind === "run" && (
                        <p className="run-start-line">
                          Run started — run <span className="plan-id" translate="no">{m.runId?.slice(0, 8)}</span> ({m.goal})
                        </p>
                      )}
                      {m.kind === "system" && <SystemMessage msg={m} ws={ws} />}
                    </div>
                    <span className="msg-meta"><Timestamp at={m.at} /></span>
                    {m.kind === "assistant" && m.id === lastAssistantStreaming && !m.content && !m.trace && (
                      <StreamPulse />
                    )}
                  </li>
                ))}
                <li aria-hidden="true" className="stream-end"><div ref={bottomRef} /></li>
              </ol>
            </div>
            <Composer
              input={state.input}
              setInput={ws.setInput}
              send={ws.send}
              stopStream={ws.stopStream}
              busy={state.busy}
              planning={state.planning}
              uploading={state.uploading}
              planToggle={state.planToggle}
              setPlanToggle={ws.setPlanToggle}
              scope={state.scope}
              docs={state.docs}
              toggleScopeDoc={ws.toggleScopeDoc}
              setScopeAll={ws.setScopeAll}
              announce={ws.announce}
              uploadFiles={ws.uploadFiles}
              inputRef={inputRef}
            />
          </main>
        </div>
      </div>
      {state.drawer && <EvidenceDrawer drawer={state.drawer} onClose={ws.closeDrawer} />}
      <Toaster toasts={state.toasts} onDismiss={ws.dismissToast} />
      <div className="visually-hidden" role="status" aria-live="polite">{state.announce}</div>
      <div className="visually-hidden" role="alert">{state.alert}</div>
    </div>
  );
}

// M-08 — system / error messages: small, flat, muted, never a card.
// M-08c names the next action (Try again re-sends the exact failed body);
// M-08b offers reattachment for runs in flight from a previous visit.
function SystemMessage({ msg, ws }) {
  if (msg.variant === "restore") {
    return (
      <div className="sysmsg">
        <p>You have a run in progress from a previous visit.</p>
        {msg.runs.map(run => (
          <button key={run.id} type="button" className="btn-quiet"
            onClick={() => ws.reattachRun(run.id)}>
            Reattach run {run.id.slice(0, 8)}
          </button>
        ))}
      </div>
    );
  }
  if (msg.variant === "error") {
    return (
      <div className="sysmsg sysmsg-error">
        <p>DocAI could not answer — {msg.text}. Your message is kept below; try again.</p>
        {msg.recover === "send" && (
          <button type="button" className="btn-quiet" onClick={ws.retrySend}>Try again</button>
        )}
      </div>
    );
  }
  return <p className="sysmsg sysmsg-note" role="status">{msg.text}</p>;
}
