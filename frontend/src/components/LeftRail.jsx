import { useState } from "react";
import { CloseIcon, PlusIcon } from "./Icons.jsx";
import { fmtRelative, middleTruncate } from "./format.js";

// Supporting rail (spec §4.1): Documents (with per-file pipeline status dots,
// never color alone) + Runs (live/recent, capped 8). The rail is not a drop
// zone — the Add documents button (multi-file picker) is the keyboard path
// for M-02. Run rows open the M-05 card by runId (T-36): an existing card in
// the stream is focused; otherwise one is appended and subscribed.
// GET /api/runs exposes planId but not the plan goal, so the plan id
// stands in as the row label (tolerated gap, same as the ReviewView precedent).
const RUN_STATUS = {
  pending: "Pending", running: "Running", completed: "Completed",
  failed: "Failed", cancelled: "Cancelled",
};

export default function LeftRail({
  sessions,
  currentSessionId,
  onSelectSession,
  onNewSession,
  docs,
  messages,
  runs,
  uploadFiles,
  removeDoc,
  inspectDoc,
  openRun,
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
      {runs.length > 0 && (
        <section className="rail-sec" aria-label="Runs">
          <h2 className="rail-head">Runs</h2>
          <ul className="rail-runs">
            {runs.map(run => {
              const cls = run.status === "completed" ? "ready"
                : run.status === "failed" ? "failed"
                : run.status === "cancelled" ? "cancelled" : "processing";
              return (
                <li key={run.id}>
                  <button type="button" className="rail-run" title={`Open run ${run.id.slice(0, 8)}`}
                    onClick={() => openRun(run.id)}>
                    <span className={`status-dot ${cls}`} aria-hidden="true" />
                    <span className="status-word">{RUN_STATUS[run.status] ?? run.status}</span>
                    <span className="rail-run-label" title={run.error ?? undefined}>
                      {run.planId ? `Plan ${run.planId.slice(0, 8)}` : run.id.slice(0, 8)}
                    </span>
                    <span className="rail-run-time">{run.createdAt ? fmtRelative(run.createdAt) : ""}</span>
                  </button>
                </li>
              );
            })}
          </ul>
        </section>
      )}
    </div>
  );
}

const UPLOAD_STATUS = { queued: "queued", processing: "processing" };

// Per-doc row: name, chunk count, status dot + word. The status comes from
// the newest M-02 row still in flight for this name; a document in the store
// is "ready". Row actions: open evidence (chunks) and remove (two-step
// inline confirm — no modal).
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
