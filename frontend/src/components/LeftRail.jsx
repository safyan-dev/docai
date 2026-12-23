// Left rail: Documents (live), Tasks and Deliverables (placeholder sections
// this case — real wiring arrives in T-26/T-28). Doc rows moved verbatim.
export default function LeftRail({ docs, activeDocId, busy, uploading, tasks, deliverables, upload, selectDoc, removeDoc, inspectDoc }) {
  return (
    <aside>
      <div className="rail-sec">
        <div className="rail-head">
          <span className={"rail-dot" + (docs.length ? " ok" : "")} aria-hidden="true" />
          <h2>📚 Documents</h2>
        </div>
        <label className="upload">{uploading ? "Embedding…" : "+ Upload .txt / .md"}
          <input type="file" accept=".txt,.md" onChange={upload} disabled={busy || uploading} hidden /></label>
        {docs.map(d => (
          <div className={"doc" + (d.id === activeDocId ? " active" : "")} key={d.id}>
            <button className="doc-open" onClick={() => { selectDoc(d); inspectDoc(d); }}>
              {d.name}<small> {d.chunks} chunks</small>
            </button>
            <button className="doc-chunks" onClick={() => inspectDoc(d)} aria-label={`View chunks for ${d.name}`} title="View chunks">▤</button>
            <button className="doc-delete" onClick={() => removeDoc(d.id)} aria-label={`Delete ${d.name}`}>✕</button>
          </div>))}
      </div>
      <div className="rail-sec">
        <div className="rail-head">
          <span className="rail-dot" aria-hidden="true" />
          <h2>🗂 Tasks</h2>
        </div>
        {tasks.length === 0
          ? <p className="rail-empty">No tasks yet.</p>
          : tasks.map(t => <div className="doc" key={t.id}>{t.name ?? t.id}</div>)}
      </div>
      <div className="rail-sec">
        <div className="rail-head">
          <span className="rail-dot" aria-hidden="true" />
          <h2>📦 Deliverables</h2>
        </div>
        {deliverables.length === 0
          ? <p className="rail-empty">No deliverables yet.</p>
          : deliverables.map(dv => <div className="doc" key={dv.id}>{dv.name ?? dv.id}</div>)}
      </div>
    </aside>
  );
}
