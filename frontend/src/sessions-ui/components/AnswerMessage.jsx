import { useEffect, useState } from "react";
import ReactMarkdown from "react-markdown";

// M-03 — assistant answer with evidence chips (spec §7.3). Prose flat on the
// canvas at a 66ch measure, streaming with the caret; numbered evidence chips
// open the Evidence Drawer on the exact chunk; the stats line is carried
// verbatim from the ChatView it absorbs.
export default function AnswerMessage({ msg, streaming, docs, openEvidence }) {
  const sources = msg.trace?.sources ?? [];
  const chips = sources.length;
  const streamingCaret = streaming && !msg.stopped;

  return (
    <div className="answer">
      {msg.trace && chips === 0 && msg.content && (
        <p className="no-sources">No sources retrieved</p>
      )}
      <div className="answer-prose">
        <ReactMarkdown>{msg.content || "…"}</ReactMarkdown>
        {streamingCaret && <span className="caret" aria-hidden="true" />}
      </div>
      {msg.stopped && <p className="stopped-marker">Answer stopped.</p>}
      {msg.trace && chips > 0 && (
        <div className="ev-row" aria-label="Evidence">
          {sources.map((s, j) => {
            const backing = docs.some(d => (s.docId ? d.id === s.docId : d.name === s.doc));
            const excerpt = s.text ?? s.excerpt;
            return (
              <button
                key={j}
                type="button"
                className="ev-chip"
                disabled={!backing}
                title={backing ? excerpt : "Source document was removed"}
                onClick={() => backing && openEvidence(s)}
              >[{j + 1}] {s.doc}{typeof s.chunkIndex === "number" ? ` · chunk ${s.chunkIndex}` : ""}</button>
            );
          })}
        </div>
      )}
      {msg.trace && msg.stats && (
        <div className="stats">
          retrieval {msg.trace.retrievalMs}ms · first token {msg.stats.ttftMs}ms · total {msg.stats.totalMs}ms · {msg.stats.promptTokens != null ? msg.stats.promptTokens : `~${msg.trace.approxTokens}`} prompt tokens · memory {msg.trace.memoryTurns} turns{msg.trace.hasSummary && " + summary"}
        </div>
      )}
      {msg.trace && (
        <details className="src-details">
          <summary>Retrieved context ({msg.trace.sources?.length ?? 0})</summary>
          {(msg.trace.sources ?? []).map((s, j) => (
            <div className="src" key={j}>
              <b>[{j + 1}] {s.doc}</b> · score {s.score}
              <p>{s.text ?? s.excerpt}</p>
            </div>
          ))}
        </details>
      )}
    </div>
  );
}

// Streaming start latency >400ms: a three-pulse dot before the first token.
export function StreamPulse() {
  const [visible, setVisible] = useState(false);
  useEffect(() => {
    const t = setTimeout(() => setVisible(true), 400);
    return () => clearTimeout(t);
  }, []);
  if (!visible) return null;
  return <span className="stream-pulse" aria-hidden="true"><i /><i /><i /></span>;
}
