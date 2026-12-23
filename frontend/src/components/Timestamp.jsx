import { fmtRelative, fmtAbsolute } from "./format.js";

// Relative timestamp with the absolute value on hover/focus (spec §7),
// tabular-nums via CSS.
export default function Timestamp({ at, className = "msg-time" }) {
  const abs = fmtAbsolute(at);
  return (
    <time className={className} dateTime={abs} title={abs}>{fmtRelative(at)}</time>
  );
}
