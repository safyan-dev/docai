import { useEffect, useRef, useState } from "react";

// Composer (spec §8.2). Row 1: scope summary + popover (native checkboxes).
// Row 2: the "Plan a run" switch — when on, submitting calls POST /api/tasks
// (the fast path, T-35); a Tier-1 intent suggestion chip appears when the
// draft matches delegation phrasing (non-blocking; Enter still sends a plain
// question until the toggle is on). Row 3: labeled textarea + submit.
// Enter sends, Shift+Enter newlines, Cmd/Ctrl+Enter submits respecting the
// toggle; paste with files creates an M-02 upload batch.
export default function Composer({
  input, setInput, send, stopStream, busy, planning, uploading,
  planToggle, setPlanToggle, scope, docs, toggleScopeDoc, setScopeAll,
  announce, uploadFiles, inputRef, formRef,
}) {
  const [scopeOpen, setScopeOpen] = useState(false);
  const scopeBtnRef = useRef(null);
  const areaRef = useRef(null);

  // Textarea grows to 6 rows, then scrolls.
  useEffect(() => {
    const el = areaRef.current;
    if (!el) return;
    el.style.height = "auto";
    const max = 6 * 24;
    el.style.height = `${Math.min(el.scrollHeight, max)}px`;
    el.style.overflowY = el.scrollHeight > max ? "auto" : "hidden";
  }, [input]);

  const submit = e => {
    e.preventDefault();
    if (!input.trim()) {
      inputRef.current?.focus();
      announce("Type a message first");
      return;
    }
    send();
  };

  const onKeyDown = e => {
    if (e.key !== "Enter" || e.shiftKey) return;
    e.preventDefault();
    if (!input.trim()) {
      inputRef.current?.focus();
      announce("Type a message first");
      return;
    }
    send();
  };

  const onScopeKeyDown = e => {
    if (e.key === "Escape") {
      e.preventDefault();
      setScopeOpen(false);
      scopeBtnRef.current?.focus();
    }
  };

  const onPaste = e => {
    const files = e.clipboardData?.files;
    if (files && files.length > 0) {
      e.preventDefault();
      uploadFiles(files);
    }
  };

  const streaming = busy;
  const submitLabel = planToggle ? "Plan this" : "Send";
  const scopeCount = scope.mode === "all" ? docs.length : scope.ids.length;
  // Tier-1 intent suggestion (spec §7.4, DECISION): imperative verb + collective
  // scope phrasing suggests the fast path. Non-blocking — pressing the chip
  // enables the toggle; Enter still sends a plain question (safe default).
  const suggestsPlan =
    !planToggle &&
    /\b(analy[sz]e|compar[ei]|synthesi[sz]e|summari[sz]e|extract|draft)\b/i.test(input) &&
    /\b(all|both|these|every|each|documents?|parallel)\b/i.test(input);

  return (
    <form className="composer" onSubmit={submit} ref={formRef}>
      {docs.length > 0 && (
        <div className="composer-row composer-scope-row">
          <button
            type="button"
            ref={scopeBtnRef}
            className="composer-scope"
            aria-expanded={scopeOpen}
            aria-haspopup="true"
            onClick={() => setScopeOpen(v => !v)}
          >Scope: {scope.mode === "all" ? "all documents" : `${scope.ids.length} selected`} ({scopeCount})</button>
          {scopeOpen && (
            <div className="scope-pop" role="group" aria-label="Retrieval scope" onKeyDown={onScopeKeyDown}>
              <label className="scope-pop-row">
                <input type="checkbox" checked={scope.mode === "all"} onChange={setScopeAll} />
                All documents
              </label>
              {docs.map(d => {
                const checked = scope.mode === "custom" && scope.ids.includes(d.id);
                return (
                  <label key={d.id} className="scope-pop-row">
                    <input type="checkbox" checked={checked} onChange={() => toggleScopeDoc(d.id)} />
                    {d.name}
                  </label>
                );
              })}
              <button type="button" className="linkish" onClick={() => { setScopeOpen(false); scopeBtnRef.current?.focus(); }}>
                Done
              </button>
            </div>
          )}
        </div>
      )}
      <div className="composer-row composer-toggle-row">
        <button
          type="button"
          className={"composer-toggle" + (planToggle ? " on" : "")}
          aria-pressed={planToggle}
          onClick={() => setPlanToggle(!planToggle)}
        >
          <span className="toggle-track" aria-hidden="true"><span className="toggle-knob" /></span>
          Plan a run
        </button>
      </div>
      {suggestsPlan && (
        <div className="composer-row composer-suggest">
          <span>This sounds like a task to delegate.</span>
          <button type="button" className="linkish" onClick={() => setPlanToggle(true)}>
            Plan this instead
          </button>
        </div>
      )}
      <div className="composer-row composer-input-row">
        <label className="composer-label" htmlFor="composer-message">Message</label>
        <textarea
          id="composer-message"
          ref={el => { areaRef.current = el; if (inputRef) inputRef.current = el; }}
          className="composer-textarea"
          value={input}
          rows={1}
          placeholder="Ask about the documents, or describe a task…"
          onChange={e => setInput(e.target.value)}
          onKeyDown={onKeyDown}
          onPaste={onPaste}
        />
        {streaming ? (
          <>
            <button type="button" className="btn-primary" disabled>
              <span className="btn-spinner" aria-hidden="true" />{submitLabel}
            </button>
            <button type="button" className="btn-quiet" onClick={stopStream}>Stop</button>
          </>
        ) : (
          <button type="submit" className="btn-primary" disabled={uploading || planning}>{submitLabel}</button>
        )}
      </div>
    </form>
  );
}
