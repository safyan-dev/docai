import LeftRail from "./LeftRail.jsx";
import ChatView from "./ChatView.jsx";
import DelegateView from "./DelegateView.jsx";
import ReviewView from "./ReviewView.jsx";
import ChunkDrawer from "./ChunkDrawer.jsx";
import Toaster from "./Toaster.jsx";

const MODES = [
  { id: "ask", label: "Ask" },
  { id: "delegate", label: "Delegate" },
  { id: "review", label: "Review" },
];

// One workspace, three hash-routed modes: #/ask (default), #/delegate,
// #/review/:taskId. The left rail + right drawer are shared across modes.
export default function WorkspaceShell({ ws }) {
  const { state } = ws;
  return (
    <div className="workspace">
      <header className="shell-top">
        <h1>DocAI</h1>
        <nav className="mode-switch" aria-label="Workspace mode">
          {MODES.map(m => (
            <button
              key={m.id}
              type="button"
              className={state.mode === m.id ? "active" : ""}
              aria-current={state.mode === m.id ? "page" : undefined}
              onClick={() => ws.setMode(m.id)}
            >{m.label}</button>
          ))}
        </nav>
      </header>
      <div className="app">
        <LeftRail
          docs={state.docs}
          activeDocId={state.activeDocId}
          busy={state.busy}
          uploading={state.uploading}
          tasks={state.tasks}
          deliverables={state.deliverables}
          upload={ws.upload}
          selectDoc={ws.selectDoc}
          removeDoc={ws.removeDoc}
          inspectDoc={ws.inspectDoc}
        />
        <main>
          {state.mode === "delegate"
            ? <DelegateView ws={ws} />
            : state.mode === "review"
              ? <ReviewView tasks={state.tasks} reviewTaskId={state.reviewTaskId} onSelectTask={ws.selectReviewTask} />
              : <ChatView
                  activeDoc={ws.activeDoc}
                  activeDocId={state.activeDocId}
                  docs={state.docs}
                  scope={state.askScope}
                  toggleScopeDoc={ws.toggleScopeDoc}
                  setScopeAll={ws.setScopeAll}
                  openEvidence={ws.openEvidence}
                  msgs={ws.msgs}
                  busy={state.busy}
                  input={state.input}
                  setInput={ws.setInput}
                  send={ws.send}
                  bottom={ws.bottom}
                />}
        </main>
      </div>
      {state.drawer && <ChunkDrawer drawer={state.drawer} onClose={ws.closeDrawer} />}
      <Toaster toasts={state.toasts} onDismiss={ws.dismissToast} />
    </div>
  );
}
