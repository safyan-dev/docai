/** Map ingest / upload status to CircleCI badge styles (one colour per row). */
export function ingestStatusBadge(status) {
  switch (status) {
    case "ready":
      return { className: "cci-badge cci-badge-green", label: "Ready" };
    case "failed":
      return { className: "cci-badge cci-badge-coral", label: "Failed" };
    case "processing":
      return { className: "cci-badge cci-badge-blue", label: "Ingesting" };
    case "queued":
      return { className: "cci-badge cci-badge-blue", label: "Queued" };
    default:
      return { className: "cci-badge cci-badge-cream", label: status ?? "Unknown" };
  }
}

/** Document upload message row status (honest MVP vocabulary). */
export function uploadRowBadge(status, labelOverride) {
  let base;
  switch (status) {
    case "ready":
      base = { className: "cci-badge cci-badge-green", label: "Ready" };
      break;
    case "failed":
      base = { className: "cci-badge cci-badge-coral", label: "Failed" };
      break;
    case "processing":
      base = { className: "cci-badge cci-badge-blue", label: "Ingesting" };
      break;
    case "queued":
    default:
      base = { className: "cci-badge cci-badge-blue", label: "Queued" };
  }
  return labelOverride ? { ...base, label: labelOverride } : base;
}