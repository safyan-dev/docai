import { fmtRelative, fmtAbsolute } from "./format.js";

// Left sidebar listing earlier chats. Desktop: a fixed rail; mobile: an overlay
// closed by default and toggled from the header.
export default function ChatRail({ sessions, currentSessionId, onSelectSession, open, onClose }) {
  const label = session => {
    const name = session.title?.trim() || session.summary?.trim() || session.id.slice(0, 8);
    return name.length > 32 ? name.slice(0, 32).trimEnd() + "…" : name;
  };

  return (
    <>
      <aside id="chat-rail" className="chat-rail" data-open={open ? "true" : undefined} aria-label="Earlier chats" aria-hidden={!open}>
        {open && <button type="button" className="chat-rail-close" aria-label="Close chats sidebar" onClick={onClose}>×</button>}
        <h2 className="chat-rail-head">Chats</h2>
        {sessions.length === 0 && <p className="chat-rail-empty">No saved chats yet</p>}
        <ul className="chat-rail-list">
          {sessions.map(session => (
            <li key={session.id}>
              <button
                type="button"
                className={"chat-rail-item" + (session.id === currentSessionId ? " active" : "")}
                aria-current={session.id === currentSessionId ? "true" : undefined}
                onClick={() => {
                  onSelectSession(session.id);
                  onClose();
                }}
              >
                <span className="chat-rail-label" title={session.title?.trim() || session.summary?.trim() || session.id}>
                  {label(session)}
                </span>
                <span className="chat-rail-time" title={fmtAbsolute(session.createdAt)}>
                  {session.createdAt ? fmtRelative(session.createdAt) : ""}
                </span>
              </button>
            </li>
          ))}
        </ul>
      </aside>
      {open && <div className="chat-rail-scrim" aria-hidden="true" onClick={onClose} />}
    </>
  );
}
