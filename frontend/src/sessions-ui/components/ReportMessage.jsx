import ReactMarkdown from "react-markdown";

const STAGE_LABELS = {
  orchestrate: "Preparing",
  workers: "Reading documents",
  verifier: "Checking citations",
  writer: "Writing report",
};

export default function ReportMessage({ msg }) {
  const active = [...msg.stages].reverse().find(stage => !stage.complete);
  const label = active ? STAGE_LABELS[active.stage] ?? active.stage : null;

  return (
    <article className="report-msg">
      {msg.busy && label && <p className="report-stage" aria-live="polite">Report: {label}…</p>}
      {msg.error && <p className="sysmsg">{msg.error}</p>}
      {msg.markdown && (
        <div className="answer-prose">
          <ReactMarkdown>{msg.markdown}</ReactMarkdown>
        </div>
      )}
      {msg.reportId && <p className="stats">Report id {msg.reportId.slice(0, 8)} — saved to this chat</p>}
    </article>
  );
}