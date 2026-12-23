import { useEffect, useMemo, useRef, useState } from "react";
import ReactMarkdown from "react-markdown";
import { deriveFeed, deriveProgress, deriveTimeline } from "../state/workspaceReducer.js";
import { AGENT_LABELS } from "./agentLabels.js";

const STATUS_LABELS = {
  queued: "Queued", running: "Running", succeeded: "Done", failed: "Failed", skipped: "Skipped",
};
const RUN_BADGES = {
  pending: { text: "Pending", cls: "warn" }, running: { text: "Running", cls: "warn" },
  completed: { text: "Completed", cls: "ok" }, failed: { text: "Failed", cls: "danger" },
  cancelled: { text: "Cancelled", cls: "danger" },
};

function fmtElapsed(ms) {
  if (ms == null || ms < 0 || !isFinite(ms)) return "—";
  const s = Math.floor(ms / 1000);
  const h = Math.floor(s / 3600), m = Math.floor((s % 3600) / 60);
  return h ? `${h}:${String(m % 60).padStart(2, "0")}:${String(s % 60).padStart(2, "0")}`
    : `${m}:${String(s % 60).padStart(2, "0")}`;
}

// Elapsed clock: re-renders once per second only while something is running
// (the run itself or any live step), so completed runs render statically.
function useTickingNow(active) {
  const [now, setNow] = useState(() => Date.now());
  useEffect(() => {
    if (!active) return;
    const t = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(t);
  }, [active]);
  return now;
}

// One timeline row. Expanded output is local state (L1 preview collapsed by
// default, expand to full output = L2).
function StepRow({ row, index, now }) {
  const [expanded, setExpanded] = useState(false);
  const cls = STATUS_LABELS[row.status] ? row.status : "queued";
  const running = row.status === "running";
  const started = row.startedAt ? Date.parse(row.startedAt) : null;
  const elapsed = running && started != null ? now - started
    : row.startedAt && row.finishedAt ? Date.parse(row.finishedAt) - started : null;
  const capability = AGENT_LABELS[row.agent] ?? (row.agent ? "Assistant" : null);
  const title = row.instruction || `Step ${index + 1}`;
  const output = row.output ?? "";
  // T-29: a failed step's persisted output IS the error (StepRunner stores
  // result.Error in the execution row), so the first line doubles as the L1
  // reason next to the status text; the full raw output stays L2 (expandable).
  const reason = row.status === "failed" && output
    ? output.split("\n")[0].slice(0, 140) : null;

  return (
    <li className={"monitor-row" + (running ? " running" : "")}>
      <span className={"monitor-dot " + cls} aria-hidden="true" />
      <div className="monitor-row-main">
        <div className="monitor-row-head">
          <span className="monitor-step-num">{index + 1}</span>
          <span className="monitor-step-title" title={title}>{title}</span>
          {capability && <span className="monitor-cap">{capability}</span>}
          {row.attempt > 1 && (
            <span className="monitor-attempt" title="This step was retried">
              retry · attempt {row.attempt}
            </span>
          )}
          <span className="monitor-elapsed">{fmtElapsed(elapsed)}{running ? " ⏱" : ""}</span>
        </div>
        <div className="monitor-meta">
          <span className={"monitor-status " + cls}>{STATUS_LABELS[row.status] ?? row.status}</span>
          {reason && <span className="monitor-reason" title={output}>{reason}</span>}
          {row.promptTokens > 0 || row.completionTokens > 0
            ? <span>{row.promptTokens + row.completionTokens} tok</span> : null}
          {output && (
            <button type="button" className="monitor-expand" aria-expanded={expanded}
              onClick={() => setExpanded(e => !e)}>
              {expanded ? "Hide output" : row.status === "failed" ? "Show raw output" : "Show output"}
            </button>
          )}
        </div>
        {output && !expanded && row.status !== "failed" && (
          <p className="monitor-preview">{output.length > 220 ? output.slice(0, 220).trimEnd() + "…" : output}</p>
        )}
        {output && expanded && (
          <pre className="monitor-output">{output}</pre>
        )}
      </div>
    </li>
  );
}

// ---- T-28: Review task list (the mode landing at bare #/review) -----------

const TASK_FILTERS = [
  { id: "all", label: "All" },
  { id: "running", label: "Running" },
  { id: "completed", label: "Completed" },
  { id: "failed", label: "Failed" },
  { id: "cancelled", label: "Cancelled" },
];

function fmtStarted(iso) {
  if (!iso) return "—";
  const d = new Date(iso);
  return isNaN(d) ? "—" : d.toLocaleString(undefined, { month: "short", day: "numeric", hour: "2-digit", minute: "2-digit" });
}

function ReviewTaskList({ ws }) {
  const { state } = ws;
  const review = state.review;

  useEffect(() => {
    ws.loadReviewTasks(review.taskFilter);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  return (
    <div className="placeholder-view">
      <div className="chat-header"><span>Review</span><b>Tasks</b></div>
      <div className="msgs">
        <div className="review-filters" role="group" aria-label="Filter tasks by status">
          {TASK_FILTERS.map(f => (
            <button key={f.id} type="button" aria-pressed={review.taskFilter === f.id}
              className={"filter-chip" + (review.taskFilter === f.id ? " active" : "")}
              onClick={() => ws.setTaskFilter(f.id)}>
              {f.label}
            </button>
          ))}
        </div>
        {review.tasks.length === 0 ? (
          <p className="hint">No tasks {review.taskFilter === "all" ? "yet" : `with status "${review.taskFilter}"`} — approve a plan in Delegate to create one.</p>
        ) : (
          <ul className="review-tasks">
            {review.tasks.map(task => {
              const badge = RUN_BADGES[task.status] ?? { text: task.status, cls: "warn" };
              const started = task.startedAt ? Date.parse(task.startedAt) : null;
              const finished = task.finishedAt ? Date.parse(task.finishedAt) : null;
              const duration = started != null && finished != null ? finished - started : null;
              const tokens = (task.promptTokens ?? 0) + (task.completionTokens ?? 0);
              return (
                <li key={task.id}>
                  <button type="button" className={"run-row " + task.status}
                    onClick={() => ws.selectReviewTask(task.id)}>
                    <span className={"monitor-badge " + badge.cls}>{badge.text}</span>
                    <span className="run-row-main">
                      {/* GET /api/runs exposes planId, not the goal text — the
                          plan id stands in as the row title (tolerated gap). */}
                      <span className="run-row-title">Task {task.planId ? task.planId.slice(0, 8) : task.id.slice(0, 8)}</span>
                      <span className="run-row-meta">
                        started {fmtStarted(task.startedAt)}
                        {" · "}
                        {duration != null ? fmtElapsed(duration) : (task.status === "running" ? "in progress" : "—")}
                        {tokens > 0 && <> · {tokens} tokens</>}
                      </span>
                      {task.error && <span className="run-row-error" title={task.error}>{task.error}</span>}
                    </span>
                  </button>
                </li>
              );
            })}
          </ul>
        )}
      </div>
    </div>
  );
}

// ---- T-28: Findings tab — deliverable viewer ------------------------------

// Verification summary chips: the counts are STRUCTURED (GET
// /api/runs/{id}/deliverable returns verification { total, verified,
// unverified, conflicting }); the chips render them at L0.
const VERIFY_CHIPS = [
  { key: "verified", glyph: "✓", label: "Verified", cls: "ok" },
  { key: "unverified", glyph: "○", label: "Unverified", cls: "warn" },
  { key: "conflicting", glyph: "⚡", label: "Conflicting", cls: "danger" },
];

function VerifyChips({ verification }) {
  return (
    <div className="findings-chips" role="list" aria-label="Verification summary">
      {VERIFY_CHIPS.map(chip => (
        <span key={chip.key} role="listitem" className={"v-chip " + chip.cls}>
          {chip.glyph} {chip.label} <b>{verification?.[chip.key] ?? 0}</b>
        </span>
      ))}
    </div>
  );
}

// Per-claim labels are NOT structured — the backend bakes "(unverified)"/
// "(conflicting)" annotations into the markdown (DeliverableBuilder.Render).
// Wrapping them in inline code lets a custom renderer turn them into the
// same badge styles; everything else renders as plain markdown.
const ANNOTATION_RE = /\((unverified|conflicting)\)/g;
function annotateLabels(md) {
  return md.replace(ANNOTATION_RE, "`($1)`");
}

function FindingsMarkdown({ content }) {
  return (
    <div className="findings-md">
      <ReactMarkdown components={{
        code({ children }) {
          const text = String(Array.isArray(children) ? children.join("") : children ?? "").trim();
          if (text === "(unverified)") return <span className="v-inline warn">○ Unverified</span>;
          if (text === "(conflicting)") return <span className="v-inline danger">⚡ Conflicting</span>;
          return <code>{children}</code>;
        },
      }}>{annotateLabels(content)}</ReactMarkdown>
    </div>
  );
}

// Findings tab content for a completed run: provenance header, verification
// legend + summary chips, evidence chips (structured references -> chunk
// drawer), actions, then the report markdown.
function FindingsPanel({ ws, runId, run, deliverable }) {
  const references = deliverable?.references ?? [];
  const docCount = new Set(references.map(r => r.docName)).size;
  const [copied, setCopied] = useState(false);

  const copy = async () => {
    await ws.copyDeliverable(deliverable.content);
    setCopied(true);
  };

  return (
    <section className="findings-panel" aria-label="Deliverable">
      <div className="findings-head">
        <h2>{deliverable.title || "Report"}</h2>
        <div className="findings-actions">
          <a className="findings-export" download
            href={`/api/runs/${runId}/deliverable/download`}>
            Export
          </a>
          <button type="button" onClick={copy}>{copied ? "Copied" : "Copy"}</button>
        </div>
      </div>

      {/* Provenance (L0): plan/run ids, doc count, verification legend. */}
      <p className="findings-prov">
        plan {run?.planId ? run.planId.slice(0, 8) : "—"} · run {runId.slice(0, 8)} · {docCount} {docCount === 1 ? "document" : "documents"} sourced
        {" · "}
        <span className="findings-legend">✓ verified · ○ unverified · ⚡ conflicting</span>
      </p>

      <VerifyChips verification={deliverable.verification} />

      {references.length > 0 && (
        <div className="findings-evidence" aria-label="Evidence">
          {references.map(r => (
            <button key={r.n} type="button" className="ref-chip"
              title={`Open chunk ${r.chunkIndex + 1} of ${r.docName}`}
              onClick={() => ws.openChunkByIndex(r.docId, r.docName, r.chunkIndex)}>
              [{r.n}] {r.docName} · chunk {r.chunkIndex + 1}
            </button>
          ))}
        </div>
      )}

      <FindingsMarkdown content={deliverable.content} />
    </section>
  );
}

// Findings tab gating: failed/cancelled runs get no deliverable section —
// the run stays auditable in the Timeline tab only.
function FindingsTab({ ws, runId, run, deliverable }) {
  const status = run?.status ?? "pending";
  if (status === "failed") {
    return (
      <div className="delegate-notice monitor-failure" role="note">
        <b>No deliverable</b>
        <p>The run failed — nothing was consolidated. The timeline stays fully auditable.</p>
      </div>
    );
  }
  if (status === "cancelled") {
    return (
      <div className="delegate-notice" role="note">
        <b>No deliverable</b>
        <p>The run was cancelled — nothing was consolidated. The timeline stays fully auditable.</p>
      </div>
    );
  }
  if (status !== "completed") {
    return <p className="hint">The deliverable appears here once the run completes.</p>;
  }
  if (!deliverable) {
    return <p className="hint">Loading deliverable…</p>;
  }
  return <FindingsPanel ws={ws} runId={runId} run={run} deliverable={deliverable} />;
}

// T-27 run monitor for #/review/<runId>, now inside a Timeline tab; T-28 adds
// the Findings tab (deliverable viewer) beside it.
export default function ReviewView({ ws, reviewTaskId }) {
  const { state } = ws;
  const review = state.review;
  // The route is the single source of truth: #/review/<runId> selects the run;
  // bare #/review shows the task list, never a stale run.
  const runId = reviewTaskId;

  if (!runId) return <ReviewTaskList ws={ws} />;

  return <RunMonitor ws={ws} runId={runId} review={review} />;
}

function RunMonitor({ ws, runId, review }) {
  // Timeline/feed/progress are pure derivations over (detail, snapshot+live
  // events); useMemo keeps the fold idempotent as either source updates.
  const rows = useMemo(() => deriveTimeline(review.run, review.events),
    [review.run, review.events]);
  const feed = useMemo(() => deriveFeed(review.run, review.events, rows),
    [review.run, review.events, rows]);
  const progress = useMemo(() => deriveProgress(review.run, review.events),
    [review.run, review.events]);

  const feedRef = useRef(null);
  useEffect(() => {
    if (feedRef.current) feedRef.current.scrollTop = feedRef.current.scrollHeight;
  }, [feed.length]);

  // Subscribe + initial fetch per selected run; cleanup aborts the stream.
  useEffect(() => {
    if (!runId) return;
    return ws.monitorRun(runId);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [runId]);

  const run = review.run;
  const status = run?.status ?? "pending";
  const anyRunning = status === "pending" || status === "running";
  const now = useTickingNow(anyRunning || rows.some(r => r.status === "running"));
  const started = run?.startedAt ? Date.parse(run.startedAt) : null;
  const finished = run?.finishedAt ? Date.parse(run.finishedAt) : null;
  const elapsed = started == null ? null : (finished ?? (anyRunning || rows.some(r => r.status === "running") ? now : finished ?? Date.now())) - started;
  const failingStep = rows.find(r => r.status === "failed");
  const cancellable = status === "pending" || status === "running";
  const badge = RUN_BADGES[status] ?? { text: status, cls: "warn" };
  const promptTokens = run?.promptTokens ?? 0, completionTokens = run?.completionTokens ?? 0;
  const activeTab = review.activeTab;

  const cancel = () => {
    if (confirm("Cancel this run? Queued steps will be skipped; the timeline stays auditable.")) {
      ws.cancelRun(runId);
    }
  };

  // T-29: a stale/unknown deep link must not hang on the "Waiting for the
  // first step event…" restore state — say so, and offer the way back.
  if (review.notFound) {
    return (
      <div className="placeholder-view">
        <div className="chat-header"><span>Review</span><b>run {runId.slice(0, 8)}</b></div>
        <div className="msgs">
          <div className="review-empty" role="note">
            <b>Task not found</b>
            <p>No run with id {runId.slice(0, 8)}… — the deep link may be stale or the task no longer exists.</p>
            <button type="button" onClick={() => { location.hash = "#/review"; }}>Back to tasks</button>
          </div>
        </div>
      </div>
    );
  }

  return (
    <div className="placeholder-view">
      <div className="chat-header"><span>Run monitor</span><b>run {runId.slice(0, 8)}</b></div>
      <div className="msgs">

        {review.error && (
          <div className="delegate-notice" role="alert">
            {review.error}
          </div>
        )}

        {/* T-28 tabs: Timeline keeps the T-27 monitor verbatim; Findings holds
            the deliverable viewer. */}
        <div className="review-tabs" role="tablist" aria-label="Review detail">
          <button type="button" role="tab" aria-selected={activeTab === "timeline"}
            className={"review-tab" + (activeTab === "timeline" ? " active" : "")}
            onClick={() => ws.setReviewTab("timeline")}>Timeline</button>
          <button type="button" role="tab" aria-selected={activeTab === "findings"}
            className={"review-tab" + (activeTab === "findings" ? " active" : "")}
            onClick={() => ws.setReviewTab("findings")}>Findings</button>
        </div>

        {activeTab === "findings" ? (
          <FindingsTab ws={ws} runId={runId} run={run} deliverable={review.deliverable} />
        ) : (
          <>
            {/* L0: orientation — status, progress, tokens, elapsed, cancel */}
            <div className="monitor-header">
              <div className="monitor-header-row">
                <span className={"monitor-badge " + badge.cls}>{badge.text}</span>
                <span className="monitor-meta-inline">
                  {progress && progress.totalSteps > 0
                    ? `Step ${Math.min(progress.completedSteps, progress.totalSteps)} of ${progress.totalSteps}`
                    : "Steps pending"}
                  {" · "}
                  {promptTokens + completionTokens} tokens
                  {promptTokens + completionTokens > 0 && <span className="monitor-meta-dim"> ({promptTokens} in / {completionTokens} out)</span>}
                  {" · "}
                  {elapsed == null ? "—" : fmtElapsed(elapsed)}
                  {anyRunning && <span className="monitor-meta-dim"> elapsed</span>}
                </span>
                <button type="button" className="delegate-actions-inline monitor-cancel"
                  disabled={!cancellable}
                  title={cancellable ? "Cancel this run" : "Only a pending or running run can be cancelled"}
                  onClick={cancel}>
                  Cancel
                </button>
              </div>
              {progress && progress.totalSteps > 0 && (
                <div className="monitor-progress" role="progressbar"
                  aria-valuemin={0} aria-valuemax={progress.totalSteps}
                  aria-valuenow={progress.completedSteps}
                  aria-label={`Run progress: ${progress.completedSteps} of ${progress.totalSteps} steps completed`}>
                  <div className="monitor-progress-bar"
                    style={{ width: `${Math.round((progress.completedSteps / progress.totalSteps) * 100)}%` }} />
                </div>
              )}
            </div>

            {/* Failure banner: the error + which step exhausted its attempts.
                The timeline below stays intact — failed runs remain auditable. */}
            {status === "failed" && (
              <div className="delegate-notice monitor-failure" role="alert">
                <b>Run failed</b>
                <p>{run?.error ?? "The run failed."}</p>
                {failingStep && <p className="monitor-meta-dim">Failing step: step {rows.indexOf(failingStep) + 1} ({failingStep.stepId})</p>}
              </div>
            )}
            {status === "cancelled" && (
              <div className="delegate-notice" role="alert">Run was cancelled — queued steps were skipped.</div>
            )}

            {/* Timeline: one row per plan step, rebuilt from the snapshot and
                updated live. Outputs are L1 preview / L2 full on expand. */}
            <div className="monitor-timeline" aria-label="Execution timeline">
              {rows.length === 0 ? (
                <p className="hint">Waiting for the first step event…</p>
              ) : (
                <ol className="monitor-rows">
                  {rows.map((row, i) => <StepRow key={row.stepId} row={row} index={i} now={now} />)}
                </ol>
              )}
            </div>

            {/* L1: plain-language activity feed, newest at bottom, auto-scroll. */}
            <div className="monitor-feed-wrap" aria-label="Activity feed">
              <h3>Activity</h3>
              <div className="monitor-feed" ref={feedRef}>
                {feed.length === 0
                  ? <p className="monitor-feed-empty">No activity yet.</p>
                  : feed.map(entry => (
                    <p key={entry.id} className={"monitor-feed-line " + entry.tone}>
                      <span className="monitor-feed-time">{new Date(entry.timestamp).toLocaleTimeString()}</span>
                      {entry.text}
                    </p>
                  ))}
              </div>
            </div>
          </>
        )}
      </div>
    </div>
  );
}
