/** Extensions aligned with backend DocumentTextExtractor (V1 ingest). */
export const UPLOAD_ACCEPT =
  ".txt,.md,.pdf,.doc,.docx,.ppt,.pptx,.xls,.xlsx";

const ALLOWED = /\.(txt|md|pdf|docx?|pptx?|xlsx?)$/i;

export function isAllowedUploadFile(name) {
  return ALLOWED.test(name ?? "");
}