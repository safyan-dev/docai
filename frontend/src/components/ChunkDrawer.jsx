// Universal right inspector drawer (T-24). The chunks payload rendering is
// moved verbatim from the old App.jsx drawer.
export default function ChunkDrawer({ drawer, onClose }) {
  if (drawer.type !== "chunks") return null;
  const inspect = drawer.payload;
  return (
    <div className="drawer-backdrop" onClick={onClose}>
      <div className="drawer" role="dialog" aria-modal="true" aria-label={`Chunks for ${inspect.name}`} onClick={e => e.stopPropagation()}>
        <div className="drawer-head">
          <div>
            <h3>{inspect.name}</h3>
            <small>{inspect.loading ? "Loading chunks…" : inspect.error ? "Could not load chunks" : `${inspect.totalChunks} chunks`}</small>
          </div>
          <button onClick={onClose} aria-label="Close chunks">✕</button>
        </div>
        <div className="drawer-body">
          {inspect.loading
            ? <p className="drawer-hint">Loading chunks…</p>
            : inspect.error
              ? <p className="drawer-hint">{inspect.error}</p>
              : !inspect.chunks?.length
                ? <p className="drawer-hint">No chunks found.</p>
                : inspect.chunks.map(chunk => (
                    <div className="chunk" key={chunk.index}>
                      <div className="chunk-head">Chunk {chunk.index + 1}</div>
                      <pre className="chunk-text">{chunk.text}</pre>
                    </div>
                  ))
          }
        </div>
      </div>
    </div>
  );
}
