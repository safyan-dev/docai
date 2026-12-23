import { useEffect, useMemo, useRef, useState } from "react";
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
          {row.promptTokens > 0 || row.completionTokens > 0
            ? <span>{row.promptTokens + row.completionTokens} tok</span> : null}
          {output && (
            <button type="button" className="monitor-expand" aria-expanded={expanded}
              onClick={() => setExpanded(e => !e)}>
              {expanded ? "Hide output" : "Show output"}
            </button>
          )}
        </div>
        {output && !expanded && (
          <p className="monitor-preview">{output.length > 220 ? output.slice(0, 220).trimEnd() + "…" : output}</p>
        )}
        {output && expanded && (
          <pre className="monitor-output">{output}</pre>
        )}
      </div>
    </li>
  );
}

// T-27: live run monitor for #/review/<runId> — L0 header, per-step timeline,
// L1 activity feed, deliverable on completion, failure banner.
export default function ReviewView({ ws, reviewTaskId }) {
  const { state } = ws;
  const review = state.review;
  // The route is the single source of truth: #/review/<runId> selects the run;
  // bare #/review (or leaving Review) shows the empty hint, never a stale run.
  const runId = reviewTaskId;

  // Timeline/feed/progress are pure derivations over (detail, snapshot+live
  // events); useMemo keeps the fold idempotent as either source updates.
  const rows = useMemo(() => deriveTimeline(review.run, review.events),
    [review.run, review.events]);
  const feed = useMemo(() => deriveFeed(review.run, review.events, rows),
    [review.run, review.events, rows]);
  const progress = useMemo(() => deriveProgress(review.run, review.events),
    [review.run, review.events]);

  const feedRef = useRef(null);
  const reportRef = useRef(null);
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

  if (!runId) {
    return (
      <div className="placeholder-view">
        <div className="chat-header"><span>Run monitor</span></div>
        <div className="msgs"><p className="hint">Select a run to inspect its execution timeline — live events land here as they happen.</p></div>
      </div>
    );
  }

  const cancel = () => {
    if (confirm("Cancel this run? Queued steps will be skipped; the timeline stays auditable.")) {
      ws.cancelRun(runId);
    }
  };

  return (
    <div className="placeholder-view">
      <div className="chat-header"><span>Run monitor</span>{runId && <b>run {runId.slice(0, 8)}</b>}</div>
      <div className="msgs">

        {review.error && (
          <div className="delegate-notice" role="alert">
            {review.error}
          </div>
        )}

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

        {/* Completion: minimal deliverable panel (full findings UI is T-28).
            The markdown body already embeds the verification legend. */}
        {review.deliverable && (
          <div className="monitor-deliverable" ref={reportRef}>
            <div className="monitor-deliverable-head">
              <b>{review.deliverable.title || "Report"}</b>
              <button type="button" className="monitor-report-link"
                onClick={() => reportRef.current?.scrollIntoView({ behavior: "smooth", block: "start" })}>
                Open report
              </button>
            </div>
            <pre className="monitor-deliverable-body">{review.deliverable.content}</pre>
          </div>
        )}
      </div>
    </div>
  );
}
