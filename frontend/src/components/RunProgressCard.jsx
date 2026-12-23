import { useEffect, useLayoutEffect, useRef, useState } from "react";
import { deriveTimeline, deriveFeed, deriveProgress } from "../state/workspaceReducer.js";
import { AGENT_LABELS } from "./agentLabels.js";
import { CheckIcon, CloseIcon, WarningIcon } from "./Icons.jsx";
import { fmtAbsolute, fmtRelative } from "./format.js";

// M-05 — live run progress card (spec §7.5). Three levels of one card:
// L0 status header (badge, progressbar, tokens, cost, elapsed, cancel),
// L1 step rows + plain-language activity feed, L2 per-step output / attempt
// history / full-audit disclosures. Every timeline value derives from the
// run-card slice (run detail + snapshot-then-live event replay), so the card
// renders correctly from the snapshot alone — a reload mid-run restores the
// identical timeline via the rail Runs section or the M-08b restore message.

const STATUS_WORDS = {
  pending: "Pending",
  running: "Running",
  completed: "Completed",
  failed: "Failed",
  cancelled: "Cancelled",
};

const STEP_WORDS = {
  queued: "Queued",
  running: "Running",
  succeeded: "Succeeded",
  failed: "Failed",
  skipped: "Skipped",
};

// Status dots reuse the rail's vocabulary classes (§4.1) — dot + word, never
// color alone (§9.7).
const STEP_DOTS = {
  queued: "queued",
  running: "processing",
  succeeded: "ready",
  failed: "failed",
  skipped: "cancelled",
};

function clamp(text, max) {
  const t = (text ?? "").trim();
  return t.length > max ? t.slice(0, max).trimEnd() + "…" : t;
}

function firstLine(text) {
  return (text ?? "").split("\n")[0].trim();
}

function fmtClock(ms) {
  if (ms == null || !isFinite(ms) || ms < 0) return "";
  const s = Math.max(0, Math.floor(ms / 1000));
  const m = Math.floor(s / 60);
  const h = Math.floor(m / 60);
  const two = n => String(n).padStart(2, "0");
  return h > 0 ? `${h}:${two(m % 60)}:${two(s % 60)}` : `${m}:${two(s % 60)}`;
}

export default function RunProgressCard({ msg, card, runCancel, retryRunStream, announce }) {
  const headRef = useRef(null);
  const feedRef = useRef(null);
  const feedPaused = useRef(false);
  const seenEvents = useRef(null);
  const confirmTimer = useRef(null);
  const [confirming, setConfirming] = useState(false);
  const [now, setNow] = useState(() => Date.now());

  const run = card?.run ?? null;
  const events = card?.events ?? [];
  const rows = deriveTimeline(run, events);
  const feed = deriveFeed(run, events, rows);
  const progress = deriveProgress(run, events);
  const status = run?.status ?? "pending";
  const live = status === "running" || status === "pending";

  // Ticking clock: 1s while pending/running; terminal cards freeze and the
  // refreshed detail's durationMs becomes the final figure (spec §7.5).
  useEffect(() => {
    if (!live) return undefined;
    const t = setInterval(() => setNow(Date.now()), 1000);
    return () => clearInterval(t);
  }, [live]);

  // Opened from the rail (or re-clicked there): scroll the card into view and
  // move focus onto its header so keyboard and screen-reader users land on
  // it. focusSeq increments on every open request.
  useEffect(() => {
    if (!msg.focusSeq) return undefined;
    headRef.current?.scrollIntoView({ block: "nearest" });
    headRef.current?.focus({ preventScroll: true });
    return undefined;
  }, [msg.focusSeq]);

  // Polite announcements for step-level events (spec §8.5): step starts and
  // retries only — terminal states are announced by the hook (assertive for
  // run.failed), and the progressbar's own aria-label carries quantitative
  // state. The snapshot replay on mount is silent; only live events speak.
  useEffect(() => {
    if (seenEvents.current === null) {
      seenEvents.current = events.length;
      return;
    }
    if (events.length <= seenEvents.current) return;
    const numbers = new Map();
    rows.forEach((row, i) => numbers.set(row.stepId, i + 1));
    for (let i = seenEvents.current; i < events.length; i++) {
      const ev = events[i];
      if (ev.type === "step.started") {
        const n = numbers.get(ev.payload?.stepId) ?? rows.length + 1;
        const row = rows.find(r => r.stepId === ev.payload?.stepId);
        announce(`Step ${n} of ${rows.length} started: ${clamp(row?.instruction, 40) || "step"}`);
      } else if (ev.type === "step.retrying") {
        const n = numbers.get(ev.payload?.stepId) ?? rows.length + 1;
        announce(`Step ${n} retrying (attempt ${ev.payload?.attempt ?? "?"})`);
      }
    }
    seenEvents.current = events.length;
  }, [events, rows, announce]);

  // Activity feed auto-scrolls while the run is live (newest at bottom);
  // hovering or focusing inside pauses it (spec §7.5).
  useLayoutEffect(() => {
    const el = feedRef.current;
    if (el && !feedPaused.current && live) el.scrollTop = el.scrollHeight;
  }, [feed.length, live]);

  useEffect(() => () => clearTimeout(confirmTimer.current), []);

  // Two-step inline cancel (spec §7.5): press swaps the button to
  // "Confirm cancel?" for 3s; the second press confirms. No modal.
  function pressCancel() {
    if (confirming) {
      clearTimeout(confirmTimer.current);
      setConfirming(false);
      runCancel(msg.runId);
      return;
    }
    setConfirming(true);
    clearTimeout(confirmTimer.current);
    confirmTimer.current = setTimeout(() => setConfirming(false), 3000);
  }

  if (!card) return null;

  if (card.notFound) {
    return (
      <div className="run-card">
        <p className="run-note">This run no longer exists. It may have been removed with its documents, or the id is stale.</p>
      </div>
    );
  }

  const startedMs = run?.startedAt ? Date.parse(run.startedAt) : null;
  const createdMs = run?.createdAt ? Date.parse(run.createdAt) : null;
  const finishedMs = run?.finishedAt ? Date.parse(run.finishedAt) : null;
  const settledMs = run?.durationMs ?? (finishedMs != null && startedMs != null ? finishedMs - startedMs : null);
  const liveMs = startedMs != null ? now - startedMs : createdMs != null ? now - createdMs : null;
  const clock = live ? liveMs : settledMs;

  const tokens = run?.promptTokens != null || run?.completionTokens != null;
  const cost = run?.estimatedCostUsd;
  const failingStepIndex = status === "failed" ? rows.findIndex(r => r.status === "failed") : -1;

  return (
    <div className="run-card">
      <header className="run-head" ref={headRef} tabIndex={-1}>
        <span className="run-id" translate="no">Run {msg.runId.slice(0, 8)}</span>
        <span className={`run-badge ${status}`}>
          {status === "completed" && <CheckIcon />}
          {status === "failed" && <WarningIcon />}
          {status === "cancelled" && <CloseIcon />}
          {(status === "pending" || status === "running") && <span className="run-badge-dot" aria-hidden="true" />}
          {STATUS_WORDS[status] ?? status}
        </span>
        <span className="run-head-spacer" />
        {live && (
          confirming
            ? <button type="button" className="btn-quiet run-cancel-confirm" onClick={pressCancel}>Confirm cancel?</button>
            : <button type="button" className="btn-quiet" onClick={pressCancel}>Cancel run</button>
        )}
        {!live && (
          <button type="button" className="btn-quiet" disabled
            title="Only a pending or running run can be cancelled">
            Cancel run
          </button>
        )}
      </header>

      {status === "failed" && (
        <div className="run-failure">
          <p><b>Run failed</b></p>
          <p>{firstLine(run?.error) || "The run ended with an error."}</p>
          {failingStepIndex >= 0 && (
            <p className="run-failing-step">Failing step: step {failingStepIndex + 1} ({rows[failingStepIndex].stepId})</p>
          )}
          <div className="run-recovery">
            <button type="button" className="btn-quiet" disabled
              title="Retry as a new plan arrives with the deliverable slice — the plan composer is the path meanwhile">
              Retry as new plan
            </button>
          </div>
        </div>
      )}
      {status === "cancelled" && (
        <div className="run-cancelled-state">
          <p>Run cancelled — queued steps were skipped.</p>
          <div className="run-recovery">
            <button type="button" className="btn-quiet" disabled
              title="Retry as a new plan arrives with the deliverable slice — the plan composer is the path meanwhile">
              Retry as new plan
            </button>
          </div>
        </div>
      )}

      {card.reconnecting && (
        <div className="run-reconnect" role="status">
          <p>Live updates lost — reconnecting…</p>
          <button type="button" className="btn-quiet" onClick={() => retryRunStream(msg.runId)}>Retry now</button>
        </div>
      )}
      {card.error && !card.reconnecting && (
        <p className="run-note run-note-error">{card.error}</p>
      )}
      {card.cancelNote && (
        <p className="run-cancel-note" role="status">{card.cancelNote}</p>
      )}

      {/* L0 — quantitative state */}
      {progress ? (
        <>
          <div
            className="run-progress"
            role="progressbar"
            aria-valuemin={0}
            aria-valuemax={progress.totalSteps}
            aria-valuenow={progress.completedSteps}
            aria-label={`Run progress: ${progress.completedSteps} of ${progress.totalSteps} steps completed`}
          >
            <div className="run-progress-fill" style={{ width: `${Math.min(100, Math.round((progress.completedSteps / progress.totalSteps) * 100))}%` }} />
          </div>
          <p className="run-progress-text">Step {progress.completedSteps} of {progress.totalSteps}</p>
        </>
      ) : (
        <p className="run-progress-text">{status === "pending" ? "Waiting for the worker…" : "Waiting for step updates…"}</p>
      )}
      <p className="run-stats">
        {clock != null && <span>elapsed {fmtClock(clock)}</span>}
        {tokens && <span> · {run.promptTokens ?? 0} prompt tokens · {run.completionTokens ?? 0} completion tokens</span>}
        {cost != null && <span> · est. ${Number(cost).toFixed(4)}</span>}
      </p>

      {/* L1 — step rows (rows stream in from step.started / the snapshot) */}
      <ul className="run-steps" aria-label="Plan steps">
        {rows.length === 0 && <li className="run-note">No steps have started yet.</li>}
        {rows.map((row, i) => (
          <StepRow key={row.stepId} row={row} n={i + 1} now={now} run={run} />
        ))}
      </ul>

      {/* L1 — plain-language activity feed (newest at bottom, not a live
          region: the polite region carries the narrative, spec §8.5) */}
      {feed.length > 0 && (
        <div
          className="run-feed"
          ref={feedRef}
          aria-label="Activity"
          onMouseEnter={() => { feedPaused.current = true; }}
          onMouseLeave={() => { feedPaused.current = false; }}
          onFocus={() => { feedPaused.current = true; }}
          onBlur={e => { if (!e.currentTarget.contains(e.relatedTarget)) feedPaused.current = false; }}
        >
          {feed.map(f => (
            <p key={f.id} className={`run-feed-line ${f.tone}`}>
              {f.text}
              <time dateTime={fmtAbsolute(f.timestamp)} title={fmtAbsolute(f.timestamp)}>{fmtRelative(f.timestamp)}</time>
            </p>
          ))}
        </div>
      )}

      {/* L2 — card-level audit replay (newest first, append-only truth) */}
      {events.length > 0 && (
        <details className="run-audit">
          <summary>Full audit ({events.length} events)</summary>
          <ol className="run-audit-list">
            {[...events].reverse().map(ev => (
              <li key={`${ev.sequence}-${ev.type}`}>
                <span className="run-audit-type" translate="no">{ev.type}</span>
                <span className="run-audit-payload">{summarizePayload(ev.payload)}</span>
                <time dateTime={fmtAbsolute(ev.timestampUtc)} title={fmtAbsolute(ev.timestampUtc)}>{fmtAbsolute(ev.timestampUtc)}</time>
              </li>
            ))}
          </ol>
        </details>
      )}

      {/* Completion: the deliverable CARD is the next slice — minimal line +
          link placeholder now (T-37 lands the full M-06 message). */}
      {status === "completed" && (
        <div className="run-complete">
          <p>Report ready{card.deliverable?.title ? ` — ${card.deliverable.title}` : ""}.</p>
          <button type="button" className="btn-quiet" disabled
            title="The full report message arrives with the deliverable slice — the rail and run detail carry the results meanwhile">
            Open report
          </button>
        </div>
      )}
    </div>
  );
}

function summarizePayload(payload) {
  if (payload == null) return "";
  try {
    const text = JSON.stringify(payload);
    return text.length > 120 ? text.slice(0, 120).trimEnd() + "…" : text;
  } catch {
    return "";
  }
}

// One plan step (L1 row). Per-step elapsed ticks while running and freezes on
// completion; the failed row's first error line renders inline (the T-29
// pattern); output disclosure is L2 (spec §7.5).
function StepRow({ row, n, now, run }) {
  const running = row.status === "running";
  const label = AGENT_LABELS[row.agent] ?? row.agent ?? "";
  const startedMs = row.startedAt ? Date.parse(row.startedAt) : null;
  const finishedMs = row.finishedAt ? Date.parse(row.finishedAt) : null;
  const durMs = startedMs != null
    ? (finishedMs != null ? finishedMs - startedMs : running ? now - startedMs : null)
    : null;
  const output = row.output ?? "";
  const preview = clamp(output.replace(/\s+/g, " "), 220);
  const firstError = row.status === "failed" ? firstLine(output) : null;
  const attempts = (run?.executions ?? []).filter(e => e.stepId === row.stepId);

  return (
    <li className={`run-step is-${row.status}`}>
      <span className="run-step-num" aria-hidden="true">{n}</span>
      <div className="run-step-main">
        <div className="run-step-title">{clamp(row.instruction, 40) || `Step ${n}`}</div>
        <div className="run-step-meta">
          <span className={`status-dot ${STEP_DOTS[row.status] ?? "queued"}`} aria-hidden="true" />
          <span className="status-word">{STEP_WORDS[row.status] ?? row.status}</span>
          {row.retried && <span className="run-attempt">retry · attempt {row.attempt}</span>}
          {label && <span className="run-cap">{label}</span>}
          <span className="run-docs">documents: all</span>
          {durMs != null && <span className="run-step-elapsed">{fmtClock(durMs)}</span>}
          {(row.promptTokens > 0 || row.completionTokens > 0) && (
            <span className="run-step-tokens">{row.promptTokens + row.completionTokens} tokens</span>
          )}
        </div>
        {firstError && <p className="run-step-error">{firstError}</p>}
        {!firstError && preview && <p className="run-step-preview">{preview}</p>}
        {(output || attempts.length > 1) && (
          <details className="run-step-details">
            <summary>{row.status === "failed" ? "Show raw output" : "Show output"}</summary>
            <pre className="run-output">{output || "(no output recorded)"}</pre>
            {attempts.length > 1 && (
              <ul className="run-attempts">
                {attempts.map(a => (
                  <li key={a.id}>
                    attempt {a.attempt} · {STEP_WORDS[a.status] ?? a.status}
                    {a.durationMs != null && ` · ${fmtClock(a.durationMs)}`}
                  </li>
                ))}
              </ul>
            )}
          </details>
        )}
      </div>
      {running && <span className="run-pulse" aria-hidden="true" />}
    </li>
  );
}
