/**
 * Normalizes GET /api/sessions/:id (and message rows) into UI workspace shapes.
 */

export function normalizeSessionMessageRow(row, index, total) {
  const role = String(row?.role ?? "").toLowerCase();
  const content = typeof row?.content === "string" ? row.content : "";
  const at =
    typeof row?.at === "number" && !Number.isNaN(row.at)
      ? row.at
      : Date.now() - (total - index) * 1000;
  const id = typeof row?.id === "string" && row.id ? row.id : `srv-${index}-${role}`;

  if (role === "user") {
    return { id, kind: "user", text: content, at };
  }

  return {
    id,
    kind: "assistant",
    content,
    trace: null,
    stats: null,
    stopped: false,
    at,
  };
}

export function mapServerMessages(rows) {
  if (!Array.isArray(rows)) return [];
  return rows.map((row, index) => normalizeSessionMessageRow(row, index, rows.length));
}

export function normalizeSessionSummary(row) {
  return {
    id: String(row?.id ?? ""),
    title: typeof row?.title === "string" ? row.title : "",
    summary: typeof row?.summary === "string" ? row.summary : "",
    createdAt: row?.createdAt ?? null,
  };
}

export function normalizeSessionDocumentRow(row) {
  return {
    id: String(row?.id ?? ""),
    name: typeof row?.name === "string" ? row.name : "document",
    chunks: row?.chunks ?? null,
    uploadedAt: row?.uploadedAt ?? null,
    ingestStatus: row?.status ?? "ready",
    error: row?.error ?? null,
  };
}