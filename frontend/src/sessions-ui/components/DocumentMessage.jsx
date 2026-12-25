import { useState } from "react";
import { CheckIcon, WarningIcon } from "./Icons.jsx";
import { fmtSize, middleTruncate } from "./format.js";
import { uploadRowBadge } from "../lib/statusBadges.js";

// M-02 — document drop / upload message (spec §7.2). One message per drop
// event, one row per file. Per-file pipeline status uses the two-phase honest
// MVP vocabulary: the backend's chunking and embedding complete synchronously
// inside one POST /api/docs request, so "processing" labels the whole request
// in flight and "ready" lands on its 200. The status field is modeled as the
// full enum now so a future ingestion status stream is a re-label, not a
// re-architecture.
const STATUS = {
  queued: { word: "Queued", cls: "queued" },
  processing: { word: "Chunking and embedding", cls: "processing" },
  ready: { word: "Ready", cls: "ready" },
  failed: { word: "Failed", cls: "failed" },
};

const OVERFLOW = 6;

export default function DocumentMessage({ msg }) {
  const [showAll, setShowAll] = useState(false);
  const failures = msg.files.filter(f => f.status === "failed");
  const visible = showAll || msg.files.length <= OVERFLOW ? msg.files : msg.files.slice(0, 3);

  return (
    <div className="docmsg">
      <p className="docmsg-head">
        {msg.files.length === 1
          ? <>Added <b title={msg.files[0].name}>{middleTruncate(msg.files[0].name)}</b></>
          : `Added ${msg.files.length} documents`}
      </p>
      <ul className="docmsg-rows">
        {visible.map(f => {
          const st = STATUS[f.status] ?? STATUS.queued;
          const badge = uploadRowBadge(f.status, st.word);
          return (
            <li key={f.id} className={`docmsg-row ${st.cls}`}>
              <span className={badge.className}>{badge.label}</span>
              {f.status === "ready" && <CheckIcon aria-hidden />}
              {f.status === "failed" && <WarningIcon aria-hidden />}
              <span className="docmsg-name" title={f.name}>{middleTruncate(f.name, 40)}</span>
              <span className="docmsg-meta">
                {f.status === "ready" && f.chunks != null
                  ? `${f.chunks} chunks`
                  : f.status === "failed"
                    ? f.error
                    : fmtSize(f.size)}
              </span>
            </li>
          );
        })}
      </ul>
      {msg.files.length > OVERFLOW && (
        <button type="button" className="linkish" aria-expanded={showAll}
          onClick={() => setShowAll(v => !v)}>
          {showAll ? "Show fewer" : `Show all ${msg.files.length} files`}
        </button>
      )}
      {failures.length > 0 && (
        <p className="docmsg-recovery" role="note">
          {failures.length} of {msg.files.length} {msg.files.length === 1 ? "file" : "files"} failed. Only .txt, .md, .pdf and .docx are supported.
        </p>
      )}
      {msg.note && <p className="docmsg-note">{msg.note}</p>}
    </div>
  );
}
