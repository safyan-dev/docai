import { useEffect } from "react";
import ReactMarkdown from "react-markdown";

// Ask mode: per-doc chat. Composer + message stream + stats + retrieved-context
// details moved verbatim from the old App.jsx — behavior is unchanged.
// T-25 adds: a scope chip row next to the composer (which docs the chat
// retrieves from) and clickable evidence chips on assistant answers.
export default function ChatView({ activeDoc, activeDocId, docs, scope, toggleScopeDoc, setScopeAll, msgs, busy, input, setInput, send, bottom, openEvidence }) {
  useEffect(() => {
    bottom.current?.scrollIntoView({ behavior: "smooth" });
  }, [msgs, bottom]);

  const sources = m => (m.trace?.sources ?? []);

  return (
    <>
      <div className="chat-header">
        {activeDoc
          ? <><b>{activeDoc.name}</b><span>{activeDoc.chunks} chunks</span></>
          : <span>Select a document from the sidebar</span>}
      </div>
      <div className="msgs">
        {msgs.length === 0 && (
          <p className="hint">
            {activeDocId
              ? "Ask a question about this document."
              : "Upload or select a document to start a chat."}
          </p>
        )}
        {msgs.map((m, i) => (
          <div key={i} className={"msg " + m.role}>
            <ReactMarkdown>{m.content || "…"}</ReactMarkdown>
            {busy && m.role === "assistant" && i === msgs.length - 1 && <span className="caret" />}
            {m.trace && sources(m).length > 0 && (
              <div className="ev-row" aria-label="Evidence">
                {sources(m).map((s, j) => (
                  <button key={j} type="button" className="ev-chip" title={s.text}
                    onClick={() => openEvidence(s)}>[{j + 1}] {s.doc} · chunk</button>
                ))}
              </div>
            )}
            {m.trace && m.stats && <div className="stats">
              retrieval {m.trace.retrievalMs}ms · first token {m.stats.ttftMs}ms · total {m.stats.totalMs}ms · {m.stats.promptTokens != null ? m.stats.promptTokens : `~${m.trace.approxTokens}`} prompt tokens · memory {m.trace.memoryTurns} turns{m.trace.hasSummary && " + summary"}
            </div>}
            {m.trace && <details><summary>Retrieved context ({m.trace.sources?.length ?? 0})</summary>
              {(m.trace.sources ?? []).map((s, j) => <div className="src" key={j}><b>[{j + 1}] {s.doc}</b> · score {s.score}<p>{s.text}</p></div>)}
            </details>}
          </div>))}
        <div ref={bottom} />
      </div>
      {docs.length > 0 && (
        <div className="scope-bar">
          <span className="scope-label">Scope</span>
          <button type="button" className={"scope-chip" + (scope.mode === "all" ? " active" : "")}
            onClick={setScopeAll} aria-pressed={scope.mode === "all"}>All documents</button>
          {docs.map(d => {
            const checked = scope.mode === "custom" && scope.ids.includes(d.id);
            return (
              <label key={d.id} className={"scope-chip" + (checked ? " active" : "")}>
                <input type="checkbox" checked={checked} onChange={() => toggleScopeDoc(d.id)} />
                {d.name}
              </label>
            );
          })}
        </div>
      )}
      <form onSubmit={send}>
        <input value={input} onChange={e => setInput(e.target.value)} disabled={!activeDocId}
          placeholder={activeDocId ? "Ask about this document…" : "Select a document first"} />
        <button disabled={!activeDocId || busy}>{busy ? "…" : "Send"}</button>
      </form>
    </>
  );
}
