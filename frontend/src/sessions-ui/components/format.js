// Small shared formatters used by the message components, rail, and shell.

// Relative timestamp ("2m ago") per spec §7; the absolute value goes in the
// title attribute so hover/focus carries it.
export function fmtRelative(at) {
  if (!at) return "";
  const d = typeof at === "number" ? new Date(at) : new Date(at);
  if (isNaN(d)) return "";
  const s = Math.max(0, Math.floor((Date.now() - d.getTime()) / 1000));
  if (s < 60) return "just now";
  const m = Math.floor(s / 60);
  if (m < 60) return `${m}m ago`;
  const h = Math.floor(m / 60);
  if (h < 24) return `${h}h ago`;
  return d.toLocaleDateString(undefined, { month: "short", day: "numeric" });
}

export function fmtAbsolute(at) {
  if (at == null) return "";
  const d = typeof at === "number" ? new Date(at) : new Date(at);
  return isNaN(d) ? "" : d.toLocaleString();
}

export function fmtSize(bytes) {
  if (bytes == null) return "";
  if (bytes < 1024) return `${bytes} B`;
  if (bytes < 1024 * 1024) return `${Math.max(1, Math.round(bytes / 1024))} KB`;
  return `${(bytes / (1024 * 1024)).toFixed(1)} MB`;
}

// Long file names ellipsize in the middle; the full name goes in title.
export function middleTruncate(name, max = 28) {
  if (!name || name.length <= max) return name;
  const dot = name.lastIndexOf(".");
  const ext = dot > 0 ? name.slice(dot) : "";
  const stem = dot > 0 ? name.slice(0, dot) : name;
  const keep = Math.max(1, max - ext.length - 1);
  const head = stem.slice(0, Math.ceil(keep / 2));
  const tail = stem.slice(-Math.floor(keep / 2));
  return `${head}…${tail}${ext}`;
}

export function sessionTitle(msgs) {
  const firstUser = msgs.find(m => m.kind === "user");
  if (!firstUser) return "New session";
  const text = firstUser.text.trim();
  return text.length > 48 ? text.slice(0, 48).trimEnd() + "…" : text;
}
