import { useState } from "react";
import { CloseIcon, PlusIcon } from "./Icons.jsx";
import { fmtRelative, middleTruncate } from "./format.js";

// Supporting rail (spec §4.1): chat list + documents with ingest status.
export default function LeftRail({
  sessions,
  currentSessionId,
  onSelectSession,
  onNewSession,
  docs,
  messages,
  uploadFiles,
  removeDoc,
  inspectDoc,
}) {
  return (
    <div className="rail-scroll">
      <section className="rail-sec" aria-label="Chats">
        <h2 className="rail-head">Chats</h2>
        <button type="button" className="rail-upload" onClick={onNewSession}>
          <PlusIcon />
          New chat
        </button>
        <ul className="rail-runs">
          {sessions.map(session => (
            <li key={session.id}>
              <button
                type="button"
                className={"rail-run" + (session.id === currentSessionId ? " active" : "")}
                onClick={() => onSelectSession(session.id)}
              >
                <span className="rail-run-label">
                  {session.summary?.trim() ? session.summary : session.id.slice(0, 8)}
                </span>
                <span className="rail-run-time">{session.createdAt ? fmtRelative(session.createdAt) : ""}</span>
              </button>
            </li>
          ))}
        </ul>
      </section>
      <section className="rail-sec" aria-label="Documents">
        <h2 className="rail-head">Documents</h2>
        <label className="rail-upload">
          <PlusIcon />
          Add documents
          <input
            type="file"
            accept=".txt,.md"
            multiple
            onChange={e => { uploadFiles(e.target.files); e.target.value = ""; }}
          />
        </label>
        {docs.length === 0 && (
          <p className="rail-empty">Drop .txt or .md files into the chat, or add them here.</p>
        )}
        {docs.map(doc => <DocRow key={doc.id} doc={doc} messages={messages} removeDoc={removeDoc} inspectDoc={inspectDoc} />)}
      </section>
    </div>
  );
}

const UPLOAD_STATUS = { queued: "queued", processing: "processing" };

function DocRow({ doc, messages, removeDoc, inspectDoc }) {
  const [confirming, setConfirming] = useState(false);

  let status = doc.ingestStatus ?? "ready";
  let statusWord = status === "failed" ? "Failed"
    : status === "processing" ? "Processing"
    : status === "queued" ? "Queued"
    : "Ready";
  if (doc.error && status === "failed") statusWord = doc.error;
  for (let i = messages.length - 1; i >= 0; i--) {
    const m = messages[i];
    if (m.kind !== "docs") continue;
    const row = m.files.find(f => f.name === doc.name);
    if (row && UPLOAD_STATUS[row.status]) {
      status = row.status;
      statusWord = row.status === "queued" ? "Queued" : "Chunking and embedding";
    }
    break;
  }

  return (
    <div className="rail-doc">
      {confirming ? (
        <div className="rail-doc-confirm">
          <span>Remove {middleTruncate(doc.name, 20)}?</span>
          <button type="button" className="rail-doc-btn danger" onClick={() => removeDoc(doc.id)}>Remove</button>
          <button type="button" className="rail-doc-btn" onClick={() => setConfirming(false)}>Keep</button>
        </div>
      ) : (
        <>
          <button type="button" className="rail-doc-open" title={doc.name}
            onClick={() => inspectDoc(doc)}>
            <span className={`status-dot ${status}`} aria-hidden="true" />
            <span className="status-word">{statusWord}</span>
            <span className="rail-doc-name">{middleTruncate(doc.name, 22)}</span>
            <span className="rail-doc-chunks">{doc.chunks} chunks</span>
          </button>
          <button type="button" className="rail-doc-btn icon" aria-label={`Remove ${doc.name}`}
            onClick={() => setConfirming(true)}>
            <CloseIcon />
          </button>
        </>
      )}
    </div>
  );
}