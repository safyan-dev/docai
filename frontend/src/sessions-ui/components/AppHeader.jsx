import { PlusIcon } from "./Icons.jsx";
import { sessionTitle } from "./format.js";

export default function AppHeader({
  railOpen,
  onToggleRail,
  onNewSession,
  messages,
}) {
  const title = sessionTitle(messages);

  return (
    <header className="app-header">
      <div className="app-header-brand">
        <button
          type="button"
          className="rail-toggle"
          aria-expanded={railOpen}
          aria-controls="chat-rail"
          aria-label="Toggle chats sidebar"
          onClick={onToggleRail}
        >
          ☰
        </button>
        <span className="app-logo" aria-hidden="true">◇</span>
        <div>
          <h1 className="app-title">DocAI</h1>
          <p className="app-subtitle">{title}</p>
        </div>
      </div>
      <div className="app-header-actions">
        <button type="button" className="btn-secondary" onClick={onNewSession}>
          <PlusIcon />
          New chat
        </button>
      </div>
    </header>
  );
}
