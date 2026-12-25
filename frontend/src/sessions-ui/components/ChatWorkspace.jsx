import { useEffect, useLayoutEffect, useRef, useState } from "react";
import AppHeader from "./AppHeader.jsx";
import ChatRail from "./ChatRail.jsx";
import Composer from "./Composer.jsx";
import DocumentMessage from "./DocumentMessage.jsx";
import AnswerMessage, { StreamPulse } from "./AnswerMessage.jsx";
import ReportMessage from "./ReportMessage.jsx";
import EvidenceDrawer from "./EvidenceDrawer.jsx";
import HomeHero from "./HomeHero.jsx";
import DocumentShelf from "./DocumentShelf.jsx";
import Toaster from "./Toaster.jsx";
import Timestamp from "./Timestamp.jsx";
import { isAllowedUploadFile, UPLOAD_ACCEPT } from "../lib/uploads.js";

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
  const [railOpen, setRailOpen] = useState(
    () => typeof window !== "undefined" && window.matchMedia("(min-width: 900px)").matches
  );

  useEffect(() => { inputRef.current?.focus(); }, []);

  useEffect(() => {
    if (mainRef.current) mainRef.current.inert = !!state.drawer;
  }, [state.drawer]);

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
    if (files.some(f => !isAllowedUploadFile(f.name))) {
      setInvalidDrop(true);
      clearTimeout(invalidTimer.current);
      invalidTimer.current = setTimeout(() => setInvalidDrop(false), 250);
    }
    const allowed = files.filter(f => isAllowedUploadFile(f.name));
    if (allowed.length > 0) ws.uploadFiles(allowed);
  };

  const streamingMsg = state.busy
    ? [...msgs].reverse().find(m => m.kind === "assistant" && !m.stopped)
    : null;
  const lastAssistantStreaming = streamingMsg?.id;

  const readyCount = state.docs.filter(d => (d.ingestStatus ?? "ready") === "ready").length;
  const showHome = msgs.length === 0;

  return (
    <div className="workspace workspace-v2">
      <a className="skip-link" href="#composer-message"
        onClick={e => { e.preventDefault(); inputRef.current?.focus(); }}>
        Skip to composer
      </a>
      <AppHeader
        railOpen={railOpen}
        onToggleRail={() => setRailOpen(v => !v)}
        onNewSession={ws.createNewSession}
        messages={msgs}
      />
      <div className="app">
        <ChatRail
          sessions={state.sessions}
          currentSessionId={state.sessionId}
          onSelectSession={ws.selectSession}
          open={railOpen}
          onClose={() => setRailOpen(false)}
        />
        <main
          className="chat-column"
          ref={mainRef}
        onDragEnter={onDragEnter}
        onDragOver={onDragOver}
        onDragLeave={onDragLeave}
        onDrop={onDrop}
      >
        {dragOver && (
          <div className={"drop-veil" + (invalidDrop ? " invalid" : "")} aria-hidden="true">
            <p>Drop documents to add them to this chat</p>
          </div>
        )}
        <div className="chat-inner">
          {showHome && (
            <HomeHero
              uploadFiles={ws.uploadFiles}
              docCount={state.docs.length}
              readyCount={readyCount}
            />
          )}
          {state.docs.length > 0 && (
            <DocumentShelf
              docs={state.docs}
              messages={msgs}
              inspectDoc={ws.inspectDoc}
              removeDoc={ws.removeDoc}
              uploadFiles={ws.uploadFiles}
              accept={UPLOAD_ACCEPT}
            />
          )}
          {!showHome && (
            <ol className="msgs" aria-label="Conversation">
              {msgs.map(m => (
                <li key={m.id} className={`msg msg-in msg-${m.kind}`}
                  style={delays.current.get(m.id) > 0 ? { animationDelay: `${delays.current.get(m.id)}ms` } : undefined}>
                  <span className="visually-hidden msg-role">{m.kind === "user" ? "You said" : "DocAI"}</span>
                  <div className="msg-body">
                    {m.kind === "docs" && <DocumentMessage msg={m} />}
                    {m.kind === "report" && <ReportMessage msg={m} />}
                    {m.kind === "assistant" && (
                      <AnswerMessage
                        msg={m}
                        streaming={m.id === lastAssistantStreaming}
                        docs={state.docs}
                        openEvidence={ws.openEvidence}
                      />
                    )}
                    {m.kind === "user" && <p className="user-text">{m.text}</p>}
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
          )}
          {showHome && <div className="home-scroll-pad" aria-hidden="true"><div ref={bottomRef} /></div>}
        </div>
        <Composer
          input={state.input}
          setInput={ws.setInput}
          send={ws.send}
          stopStream={ws.stopStream}
          busy={state.busy}
          uploading={state.uploading}
          scope={state.scope}
          docs={state.docs}
          toggleScopeDoc={ws.toggleScopeDoc}
          setScopeAll={ws.setScopeAll}
          announce={ws.announce}
          uploadFiles={ws.uploadFiles}
          inputRef={inputRef}
          uploadAccept={UPLOAD_ACCEPT}
        />
      </main>
      </div>
      {state.drawer && <EvidenceDrawer drawer={state.drawer} onClose={ws.closeDrawer} />}
      <Toaster toasts={state.toasts} onDismiss={ws.dismissToast} />
      <div className="visually-hidden" role="status" aria-live="polite">{state.announce}</div>
      <div className="visually-hidden" role="alert">{state.alert}</div>
    </div>
  );
}

function SystemMessage({ msg, ws }) {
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
