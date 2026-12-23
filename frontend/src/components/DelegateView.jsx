import { AGENT_LABELS } from "./agentLabels.js";

// Delegate mode (T-26): task brief composer -> POST /api/tasks -> editable
// plan cards. Users can edit what each step does (instruction, order,
// presence) — there is deliberately NO agent-creation or agent-configuration
// UI anywhere in this view: each card only displays the step's agent
// capability in plain language (Reader/Analyst/Writer/Verifier).
const EXAMPLE_TASKS = [
  "Summarize the selected documents into a one-page brief",
  "Compare the uploaded documents and list where they disagree",
  "Draft an FAQ from the knowledge base with citations",
  "Extract every question asked in the documents and answer each one",
];

// Plain-language labels live in agentLabels.js (shared with the T-27 timeline).

export default function DelegateView({ ws }) {
  const { state } = ws;
  const delegate = state.delegate;
  const plan = delegate.plan;
  const steps = plan?.steps ?? [];
  const docNames = Object.fromEntries(state.docs.map(d => [d.id, d.name]));
  const submitting = delegate.status === "submitting";
  // T-29 edge case: a run request has been made for this plan — the plan is
  // (or will be) approved server-side and immutable. Card edits freeze here
  // too so there is no silent edit path; changing the task means cancelling
  // the run and re-describing it.
  const frozen = plan != null && delegate.submittedAt != null;
  // T-29 edge case: non-blocking scope-size warning (empty scope = all docs).
  const scopeCount = delegate.scope.length > 0 ? delegate.scope.length : state.docs.length;

  const submit = e => {
    e.preventDefault();
    ws.submitPlan();
  };

  return (
    <div className="placeholder-view">
      <div className="chat-header"><span>Delegate a task to DocAI</span></div>
      <div className="msgs">
        <p className="delegate-helper">
          You describe the outcome. RAGLab plans how to get there — you approve before anything runs.
        </p>

        {scopeCount > 20 && (
          <div className="delegate-notice" role="note">
            This reads {scopeCount} documents — consider narrowing the scope.
          </div>
        )}

        <form className="delegate-composer" onSubmit={submit}>
          <textarea
            value={delegate.taskText}
            onChange={e => ws.setDelegateTask(e.target.value)}
            disabled={submitting}
            placeholder="Describe a task for RAGLab to plan…"
            aria-label="Task description"
          />
          <button type="submit" disabled={submitting || !delegate.taskText.trim()}>
            {submitting ? "Planning…" : plan ? "Plan again" : "Plan"}
          </button>
        </form>

        <div className="chip-row delegate-chip-row" aria-label="Task scope">
          {state.docs.length === 0
            ? <span className="delegate-meta">No documents yet — the plan will use the whole knowledge base.</span>
            : state.docs.map(d => (
              <button
                key={d.id}
                type="button"
                className={"delegate-scope-chip" + (delegate.scope.includes(d.id) ? " active" : "")}
                aria-pressed={delegate.scope.includes(d.id)}
                disabled={submitting}
                onClick={() => ws.toggleScope(d.id)}
              >{d.name}</button>
            ))}
        </div>

        {!plan && (
          <div className="chip-row delegate-chip-row" aria-label="Example tasks">
            {EXAMPLE_TASKS.map(chip => (
              <button
                key={chip}
                type="button"
                className="delegate-example-chip"
                aria-label={`Example task, click to prefill: ${chip}`}
                disabled={submitting}
                onClick={() => ws.setDelegateTask(chip)}
              >{chip}</button>
            ))}
          </div>
        )}

        {delegate.status === "error" && delegate.error && (
          <div className="delegate-notice" role="alert">{delegate.error}</div>
        )}

        {plan && (
          <>
            <div className="delegate-plan-head">
              <h2>Plan</h2>
              <p>{plan.goal || delegate.taskText}</p>
            </div>

            <div className="delegate-actions">
              <button type="button" className="delegate-primary" disabled={submitting || frozen} onClick={ws.approveAndRun}>
                Approve &amp; run
              </button>
              <button type="button" disabled={submitting || frozen} onClick={ws.regeneratePlan}>Regenerate plan</button>
              <button type="button" disabled={submitting || frozen} onClick={ws.addStep}>Add step</button>
            </div>

            {frozen && (
              <div className="delegate-notice delegate-frozen-notice" role="note">
                <b>Plan is approved — cancel the run and re-describe the task to change it</b>
                {delegate.runId && (
                  <button type="button" className="delegate-frozen-cancel"
                    onClick={() => { location.hash = `#/review/${encodeURIComponent(delegate.runId)}`; }}>
                    Open the run in Review to cancel it
                  </button>
                )}
              </div>
            )}

            {delegate.submittedAt && (
              <div className="delegate-frozen">
                Plan submitted · {new Date(delegate.submittedAt).toLocaleTimeString()}
              </div>
            )}
            {delegate.runNotice && <div className="delegate-notice" role="alert">{delegate.runNotice}</div>}

            {steps.map((step, i) => {
              const instruction = delegate.edits[step.id]?.instruction ?? step.instruction ?? "";
              const scopeDocs = (step.inputScope?.documentIds ?? []).map(id => docNames[id] ?? id);
              const deps = (step.dependsOn ?? [])
                .map(id => steps.findIndex(s => s.id === id))
                .filter(ix => ix >= 0)
                .map(ix => `after step ${ix + 1}`);
              return (
                <div className="delegate-card" key={step.id}>
                  <div className="delegate-card-head">
                    <span className="delegate-step-num">{i + 1}</span>
                    <b>{step.title}</b>
                    <span className="delegate-agent">{AGENT_LABELS[step.agent] ?? "Assistant"}</span>
                    <button type="button" className="delegate-icon" disabled={frozen || i === 0}
                      aria-label={`Move "${step.title}" up`} onClick={() => ws.moveStep(step.id, -1)}>↑</button>
                    <button type="button" className="delegate-icon" disabled={frozen || i === steps.length - 1}
                      aria-label={`Move "${step.title}" down`} onClick={() => ws.moveStep(step.id, 1)}>↓</button>
                    <button type="button" className="delegate-icon delegate-delete"
                      disabled={frozen}
                      aria-label={`Delete "${step.title}"`} onClick={() => ws.deleteStep(step.id)}>✕</button>
                  </div>
                  {deps.length > 0 && <div className="delegate-meta">{deps.join(" · ")}</div>}
                  <div className="delegate-meta">
                    {scopeDocs.length > 0 ? `documents: ${scopeDocs.join(", ")}` : "documents: all"}
                  </div>
                  <label className="delegate-instruction">
                    <span className="delegate-meta">Instruction</span>
                    <textarea
                      value={instruction}
                      rows={2}
                      disabled={frozen}
                      onChange={e => ws.editStep(step.id, e.target.value)}
                      aria-label={`Instruction for "${step.title}"`}
                    />
                  </label>
                </div>
              );
            })}
          </>
        )}
      </div>
    </div>
  );
}
