import { useEffect, useRef, useState } from "react";
import { PlusIcon } from "./Icons.jsx";
import { fmtRelative, sessionTitle } from "./format.js";

export default function AppHeader({
  sessions,
  currentSessionId,
  onSelectSession,
  onNewSession,
  messages,
}) {
  const [open, setOpen] = useState(false);
  const menuRef = useRef(null);
  const toggleRef = useRef(null);

  useEffect(() => {
    if (!open) return;
    const onDoc = e => {
      if (menuRef.current && !menuRef.current.contains(e.target)) setOpen(false);
    };
    const onKey = e => {
      if (e.key === "Escape") {
        e.preventDefault();
        setOpen(false);
        toggleRef.current?.focus();
      }
    };
    document.addEventListener("mousedown", onDoc);
    document.addEventListener("keydown", onKey);
    return () => {
      document.removeEventListener("mousedown", onDoc);
      document.removeEventListener("keydown", onKey);
    };
  }, [open]);

  const title = sessionTitle(messages);

  return (
    <header className="app-header">
      <div className="app-header-brand">
        <span className="app-logo" aria-hidden="true">◇</span>
        <div>
          <h1 className="app-title">DocAI</h1>
          <p className="app-subtitle">{title}</p>
        </div>
      </div>
      <div className="app-header-actions" ref={menuRef}>
        <button type="button" className="btn-secondary" onClick={onNewSession}>
          <PlusIcon />
          New chat
        </button>
        <button
          type="button"
          ref={toggleRef}
          className="btn-secondary"
          aria-expanded={open}
          onClick={() => setOpen(v => !v)}
        >
          Earlier chats
        </button>
        {open && (
          <ul className="session-menu" aria-label="Earlier chats">
            {sessions.length === 0 && (
              <li className="session-menu-empty">No saved chats yet</li>
            )}
            {sessions.map(session => (
              <li key={session.id}>
                <button
                  type="button"
                  aria-current={session.id === currentSessionId ? "true" : undefined}
                  className={"session-menu-item" + (session.id === currentSessionId ? " active" : "")}
                  onClick={() => {
                    onSelectSession(session.id);
                    setOpen(false);
                  }}
                >
                  <span className="session-menu-label">
                    {session.summary?.trim() ? session.summary : session.id.slice(0, 8)}
                  </span>
                  <span className="session-menu-time">
                    {session.createdAt ? fmtRelative(session.createdAt) : ""}
                  </span>
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </header>
  );
}