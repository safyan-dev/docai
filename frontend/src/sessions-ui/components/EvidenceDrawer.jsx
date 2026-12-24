import { useEffect, useRef } from "react";
import { CloseIcon } from "./Icons.jsx";

// Evidence drawer (spec §8.3) — the ChunkDrawer adapted. Same chunks payload;
// adds the retrieval score of the originating source when opened from an
// M-03 chip. Accessibility floor: role="dialog" + aria-modal, focus moves in
// on open (to the focused chunk element via tabindex="-1", else the close
// button), Escape closes, focus returns to the trigger on close, the chat
// behind is inert, overscroll is contained.
export default function EvidenceDrawer({ drawer, onClose }) {
  const bodyRef = useRef(null);
  const closeRef = useRef(null);
  const restoreRef = useRef(null);
  const inspect = drawer.type === "chunks" ? drawer.payload : null;

  useEffect(() => {
    restoreRef.current = document.activeElement;
    const focusInitial = () => {
      const idx = inspect?.focusIndex;
      const el = idx != null && !inspect?.loading
        ? bodyRef.current?.querySelector(`[data-chunk-index="${idx}"]`)
        : null;
      (el ?? closeRef.current)?.focus();
    };
    focusInitial();
    return () => {
      const trigger = restoreRef.current;
      if (trigger && typeof trigger.focus === "function") trigger.focus();
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  useEffect(() => {
    if (!inspect || inspect.loading || inspect.focusIndex == null) return;
    const el = bodyRef.current?.querySelector(`[data-chunk-index="${inspect.focusIndex}"]`);
    el?.scrollIntoView({ block: "start" });
  }, [inspect?.loading, inspect?.focusIndex]);

  const onKeyDown = e => {
    if (e.key === "Escape") {
      e.preventDefault();
      onClose();
    }
  };

  if (drawer.type !== "chunks") return null;
  return (
    <div className="drawer-backdrop" onClick={onClose}>
      <div
        className="drawer"
        role="dialog"
        aria-modal="true"
        aria-labelledby="evidence-drawer-title"
        onClick={e => e.stopPropagation()}
        onKeyDown={onKeyDown}
      >
        <div className="drawer-head">
          <div>
            <h3 id="evidence-drawer-title">{inspect.name}</h3>
            <small>
              {inspect.loading
                ? "Loading chunks…"
                : inspect.error
                  ? "Could not load chunks"
                  : `${inspect.totalChunks} chunks`}
            </small>
          </div>
          <button ref={closeRef} onClick={onClose} aria-label="Close evidence drawer">
            <CloseIcon />
          </button>
        </div>
        <div className="drawer-body" ref={bodyRef}>
          {inspect.loading
            ? <p className="drawer-hint">Loading chunks…</p>
            : inspect.error
              ? <p className="drawer-hint">{inspect.error}</p>
              : !inspect.chunks?.length
                ? <p className="drawer-hint">No chunks found.</p>
                : inspect.chunks.map(chunk => (
                    <div
                      className={"chunk" + (chunk.index === inspect.focusIndex ? " focused" : "")}
                      key={chunk.index}
                      data-chunk-index={chunk.index}
                      tabIndex={chunk.index === inspect.focusIndex ? -1 : undefined}
                    >
                      <div className="chunk-head">
                        Chunk {chunk.index + 1}
                        {inspect.score != null && <span className="chunk-score"> · score {inspect.score}</span>}
                      </div>
                      <pre className="chunk-text">{chunk.text}</pre>
                    </div>
                  ))
          }
        </div>
      </div>
    </div>
  );
}
