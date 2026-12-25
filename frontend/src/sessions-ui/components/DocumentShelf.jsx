import { useState } from "react";
import { CloseIcon } from "./Icons.jsx";
import { middleTruncate } from "./format.js";
import { ingestStatusBadge } from "../lib/statusBadges.js";

const UPLOAD_STATUS = { queued: "queued", processing: "processing" };

function resolveStatus(doc, messages) {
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
      statusWord = row.status === "queued" ? "Queued" : "Ingesting";
    }
    break;
  }
  return { status, statusWord };
}

export default function DocumentShelf({ docs, messages, inspectDoc, removeDoc, uploadFiles, accept }) {
  const atCap = docs.length >= 5;

  return (
    <section className="doc-shelf" aria-label="Session documents">
      <div className="doc-shelf-row">
        {docs.map(doc => (
          <DocChip
            key={doc.id}
            doc={doc}
            messages={messages}
            inspectDoc={inspectDoc}
            removeDoc={removeDoc}
          />
        ))}
        {!atCap && (
          <label className="doc-chip doc-chip-add">
            <span className="doc-chip-plus" aria-hidden="true">+</span>
            Add
            <input
              type="file"
              multiple
              accept={accept}
              onChange={e => {
                if (e.target.files?.length) uploadFiles(e.target.files);
                e.target.value = "";
              }}
            />
          </label>
        )}
      </div>
    </section>
  );
}

function DocChip({ doc, messages, inspectDoc, removeDoc }) {
  const [confirming, setConfirming] = useState(false);
  const { status, statusWord } = resolveStatus(doc, messages);
  const badge = ingestStatusBadge(status);
  const badgeLabel = status === "failed" && doc.error ? doc.error : statusWord;

  if (confirming) {
    return (
      <div className="doc-chip doc-chip-confirm">
        <span>Remove {middleTruncate(doc.name, 18)}?</span>
        <button type="button" className="chip-btn danger" onClick={() => removeDoc(doc.id)}>Remove</button>
        <button type="button" className="chip-btn" onClick={() => setConfirming(false)}>Keep</button>
      </div>
    );
  }

  return (
    <div className="doc-chip">
      <button type="button" className="doc-chip-main" onClick={() => inspectDoc(doc)} title={doc.name}>
        <span className="doc-chip-name">{middleTruncate(doc.name, 24)}</span>
        <span className={badge.className} title={badgeLabel}>{badgeLabel}</span>
      </button>
      <button
        type="button"
        className="doc-chip-remove"
        aria-label={`Remove ${doc.name}`}
        onClick={() => setConfirming(true)}
      >
        <CloseIcon />
      </button>
    </div>
  );
}