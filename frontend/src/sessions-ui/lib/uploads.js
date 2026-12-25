/** Extensions aligned with backend DocumentTextExtractor (V1 ingest). */
export const UPLOAD_ACCEPT = ".txt,.md,.pdf,.docx";

const ALLOWED = /\.(txt|md|pdf|docx)$/i;

export function isAllowedUploadFile(name) {
  return ALLOWED.test(name ?? "");
}