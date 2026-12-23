import { useState } from "react";
import { AGENT_LABELS } from "./agentLabels.js";

// M-04 plan-proposal card (spec §7.4, T-35): the delegation loop inline in the
// chat stream. States: planning (skeleton) / proposed+editable / submitting /
// approved+frozen (D-07 gate: edits disabled, run reference shown) / discarded
// / error; regenerate collapses the old card to the superseded state. All
// controls are real buttons/textareas with visible labels; the plain-language
// capability tags come from AGENT_LABELS — never agent-configuration UI.
export default function PlanCard({ msg, ws, docs }) {
  const card = ws.state.plans[msg.id];
  const [showAll, setShowAll] = useState(false);
  if (!card) return null;
  if (card.superseded) return <SupersededCard card={card} />;

  const { status, plan, planId, edits, error, runNotice, runId } = card;
  const editable = status === "proposed";
  const steps = plan?.steps ?? [];
  // Overflow state (>6 steps): first 3 + "Show all N steps" disclosure (§7.4).
  const shown = steps.length > 6 && !showAll ? steps.slice(0, 3) : steps;

  return (
    <div className={"plan-card" + (status === "discarded" ? " settled" : "")}>
      <header className="plan-head">
        <h3 className="plan-title">{status === "discarded" ? "Plan discarded" : "Proposed plan"}</h3>
        {plan?.goal && <p className="plan-goal">{plan.goal}</p>}
        {planId && <span className="plan-id" translate="no">{planId.slice(0, 8)}</span>}
        <p className="plan-scope">{scopeLine(card, docs)}</p>
      </header>

      {status === "planning" && (
        <>
          <p className="plan-state-line">
            <span className="btn-spinner" aria-hidden="true" />Planning…
          </p>
          <ul className="plan-steps" aria-hidden="true">
            <li className="plan-step skeleton" />
            <li className="plan-step skeleton" />
            <li className="plan-step skeleton" />
          </ul>
        </>
      )}

      {status !== "planning" && steps.length > 0 && (
        <ol className="plan-steps">
          {shown.map((step, i) => (
            <StepRow
              key={step.id}
              msgId={msg.id}
              step={step}
              index={i}
              plan={plan}
              editable={editable}
              discarded={status === "discarded"}
              edits={edits}
              docs={docs}
              ws={ws}
            />
          ))}
        </ol>
      )}
      {status !== "planning" && steps.length > 6 && (
        <button type="button" className="linkish plan-more"
          onClick={() => setShowAll(v => !v)}>
          {showAll ? "Show fewer steps" : `Show all ${steps.length} steps`}
        </button>
      )}

      {(status === "proposed" || status === "submitting") && (
        <div className="plan-actions">
          <button type="button" className="btn-primary" disabled={status === "submitting"}
            onClick={() => ws.approveAndRunCard(msg.id)}>
            {status === "submitting" && <span className="btn-spinner" aria-hidden="true" />}
            Approve &amp; run
          </button>
          <button type="button" className="btn-quiet" disabled={status === "submitting"}
            onClick={() => ws.regeneratePlanCard(msg.id)}>Regenerate</button>
          <button type="button" className="btn-quiet" disabled={status === "submitting"}
            onClick={() => ws.discardPlanCard(msg.id)}>Discard</button>
          <button type="button" className="btn-quiet" disabled={status === "submitting"}
            onClick={() => ws.addPlanStep(msg.id)}>Add step</button>
        </div>
      )}

      {status === "approved" && (
        <div className="plan-frozen">
          <p className="plan-gate">Plan approved and frozen · run <span className="plan-id">{runId?.slice(0, 8)}</span> started</p>
          <p className="plan-notice">Plan is approved — cancel the run and re-describe the task to change it.</p>
        </div>
      )}
      {status === "discarded" && <p className="plan-gate">Plan discarded</p>}

      {status === "error" && (
        <div className="plan-error-block">
          <p className="plan-error">{error}</p>
          <p className="plan-recovery">Try rephrasing the task; scope fewer documents.</p>
        </div>
      )}
      {runNotice && <p className="plan-error">{runNotice}</p>}
    </div>
  );
}

function StepRow({ msgId, step, index, plan, editable, discarded, edits, docs, ws }) {
  const title = step.title || "Untitled step";
  const cap = AGENT_LABELS[step.agent] ?? step.agent ?? "unknown";
  const value = edits[step.id]?.instruction ?? step.instruction ?? "";
  const instrId = `plan-instr-${msgId}-${step.id}`;
  const meta = [documentsLine(step, docs), dependsLine(plan, step)].filter(Boolean).join(" · ");
  return (
    <li className={"plan-step" + (discarded ? " settled" : "")}>
      <div className="plan-step-head">
        <span className="plan-step-num" aria-hidden="true">{index + 1}</span>
        <span className="plan-step-title">{title}</span>
        <span className="cap-tag">{cap}</span>
      </div>
      {meta && <p className="plan-step-meta">{meta}</p>}
      {editable ? (
        <>
          <label className="plan-instr-label" htmlFor={instrId}>Instruction for '{title}'</label>
          <textarea
            id={instrId}
            className="plan-instr"
            rows={2}
            value={value}
            onChange={e => ws.editPlanStep(msgId, step.id, e.target.value)}
          />
          <div className="plan-step-actions">
            <button type="button" className="plan-step-btn" disabled={index === 0}
              aria-label={`Move '${title}' up`}
              onClick={() => ws.movePlanStep(msgId, step.id, -1)}>Up</button>
            <button type="button" className="plan-step-btn" disabled={index === plan.steps.length - 1}
              aria-label={`Move '${title}' down`}
              onClick={() => ws.movePlanStep(msgId, step.id, 1)}>Down</button>
            <button type="button" className="plan-step-btn"
              aria-label={`Delete step '${title}'`}
              onClick={() => ws.deletePlanStep(msgId, step.id)}>Delete</button>
          </div>
        </>
      ) : (
        <>
          <span className="plan-instr-label" id={instrId}>Instruction for '{title}'</span>
          <p className="plan-instr-readonly">{value}</p>
        </>
      )}
    </li>
  );
}

// Superseded card (regenerate): head only + "Plan replaced" note; the old
// steps stay available read-only at L2 behind the disclosure (§7.4).
function SupersededCard({ card }) {
  return (
    <div className="plan-card settled">
      <header className="plan-head">
        <h3 className="plan-title">Plan replaced</h3>
        {card.plan?.goal && <p className="plan-goal">{card.plan.goal}</p>}
        {card.planId && <span className="plan-id" translate="no">{card.planId.slice(0, 8)}</span>}
      </header>
      <p className="plan-notice">A regenerated plan replaced this one.</p>
      <details className="plan-old">
        <summary>Show the replaced plan</summary>
        <ol className="plan-steps">
          {(card.plan?.steps ?? []).map((step, i) => (
            <li key={step.id} className="plan-step settled">
              <div className="plan-step-head">
                <span className="plan-step-num" aria-hidden="true">{i + 1}</span>
                <span className="plan-step-title">{step.title || "Untitled step"}</span>
                <span className="cap-tag">{AGENT_LABELS[step.agent] ?? step.agent ?? "unknown"}</span>
              </div>
            </li>
          ))}
        </ol>
      </details>
    </div>
  );
}

function documentsLine(step, docs) {
  const ids = step.inputScope?.documentIds ?? [];
  if (ids.length === 0) return "documents: all";
  const names = ids.map(id => docs.find(d => d.id === id)?.name ?? "removed document");
  return `documents: ${names.join(", ")}`;
}

function dependsLine(plan, step) {
  const pos = new Map((plan?.steps ?? []).map((s, i) => [s.id, i + 1]));
  const nums = (step.dependsOn ?? []).map(id => pos.get(id)).filter(n => n != null);
  return nums.length === 0 ? "" : `after step ${nums.join(", ")}`;
}

function scopeLine(card, docs) {
  const ids = card.scopeDocIds ?? [];
  if (ids.length === 0) return `Scope: all documents (${docs.length})`;
  const names = ids.map(id => docs.find(d => d.id === id)?.name).filter(Boolean);
  return `Scope: ${names.join(", ")}`;
}
