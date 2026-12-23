// Review mode placeholder shell (T-24): reads tasks from workspace state and
// honors #/review/:taskId selection. Real run/deliverable wiring is T-28.
export default function ReviewView({ tasks, reviewTaskId, onSelectTask }) {
  return (
    <div className="placeholder-view">
      <div className="chat-header"><span>Review deliverables</span></div>
      <div className="msgs">
        {tasks.length === 0 ? (
          <p className="hint">
            {reviewTaskId
              ? `Task ${reviewTaskId} is not on the board yet — deliverable review arrives in T-28.`
              : "No tasks to review yet. Deliverable review arrives in T-28."}
          </p>
        ) : (
          <ul className="task-list">
            {tasks.map(t => (
              <li key={t.id} className={"task-row" + (t.id === reviewTaskId ? " active" : "")}>
                <button type="button" className="doc-open" onClick={() => onSelectTask(t.id)}>
                  <span className="rail-dot" aria-hidden="true" />
                  {t.name ?? t.id}
                </button>
              </li>
            ))}
          </ul>
        )}
      </div>
    </div>
  );
}
