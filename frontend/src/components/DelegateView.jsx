// Delegate mode placeholder (T-24): composer shell + example task chips, all
// disabled. The real planner flow arrives in T-26.
const EXAMPLE_CHIPS = [
  "Summarize the selected document",
  "Compare the two most recent uploads",
  "Draft an FAQ from the knowledge base",
];

export default function DelegateView() {
  return (
    <div className="placeholder-view">
      <div className="chat-header"><span>Delegate a task to RAGLab</span></div>
      <div className="msgs">
        <p className="hint">Task planning arrives in T-26. The composer below is a shell for now.</p>
        <form className="task-composer" onSubmit={e => e.preventDefault()}>
          <input disabled placeholder="Describe a task for RAGLab to plan…" aria-label="Task description" />
          <button type="button" disabled>Plan</button>
        </form>
        <div className="chip-row" aria-label="Example tasks">
          {EXAMPLE_CHIPS.map(chip => (
            <button key={chip} type="button" className="task-chip" disabled aria-disabled="true">{chip}</button>
          ))}
        </div>
      </div>
    </div>
  );
}
