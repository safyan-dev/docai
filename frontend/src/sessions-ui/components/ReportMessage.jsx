import ReactMarkdown from "react-markdown";

const STAGE_LABELS = {
  orchestrate: "Preparing",
  workers: "Reading documents",
  verifier: "Checking citations",
  writer: "Writing report",
};

// The deliverable builder marks claims with * (unverified) / * (conflicting)*
// italics; render them as trust chips instead of inline noise.
function TrustNote({ children }) {
  const text = String(children ?? "");
  const conflict = /conflicting/i.test(text);
  return <span className={"trust-note" + (conflict ? " trust-note-conflict" : "")}>{text}</span>;
}

export default function ReportMessage({ msg }) {
  const active = [...msg.stages].reverse().find(stage => !stage.complete);
  const label = active ? STAGE_LABELS[active.stage] ?? active.stage : null;

  return (
    <article className="report-msg">
      {msg.busy && label && <p className="report-stage" aria-live="polite">Report: {label}…</p>}
      {msg.error && <p className="sysmsg">{msg.error}</p>}
      {msg.markdown && (
        <div className="answer-prose">
          <ReactMarkdown components={{ em: TrustNote }}>{msg.markdown}</ReactMarkdown>
        </div>
      )}
      {msg.reportId && <p className="stats">Report id {msg.reportId.slice(0, 8)} — saved to this chat</p>}
    </article>
  );
}