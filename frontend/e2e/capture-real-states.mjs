/**
 * Live browser captures against Vite (5173) + API on 5080 (E2eHost with fakes).
 * Requires: E2eHostRunner (with TestFakeReportWriterPauseMs), `npx vite --host 127.0.0.1 --port 5173`
 */
import { chromium } from "playwright";
import { createHash } from "node:crypto";
import { mkdir, readFile } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const outDir = process.argv[2];
if (!outDir) {
  console.error("Usage: node capture-real-states.mjs <outputDir>");
  process.exit(1);
}
await mkdir(outDir, { recursive: true });

const base = "http://127.0.0.1:5173";

const browser = await chromium.launch();
const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });

const shot = async name => {
  const file = path.join(outDir, name);
  await page.screenshot({ path: file, fullPage: true });
  console.log("wrote", file);
};

const md5 = async file => {
  const buf = await readFile(file);
  return createHash("md5").update(buf).digest("hex");
};

await page.goto(base);
await page.getByRole("heading", { name: "Ask your documents anything" }).waitFor({ timeout: 10000 });
await shot("01-home-empty.png");

await page.getByText("Upload documents", { exact: true }).waitFor({ timeout: 10000 });

const sample =
  process.env.SAMPLE_FAQ ??
  path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..", "sample-faq.md");

let releaseUpload;
const uploadHeld = new Promise(resolve => {
  releaseUpload = resolve;
});

await page.route(/\/api\/sessions\/[^/]+\/documents$/, async route => {
  if (route.request().method() !== "POST") {
    await route.continue();
    return;
  }
  await uploadHeld;
  await route.continue();
});

const fileInput = page.locator(".home-upload input[type='file']");
await fileInput.setInputFiles(sample);

const processingBadge = page.locator(".docmsg-row .cci-badge-blue").first();
await processingBadge.waitFor({ state: "visible", timeout: 10000 });
const readyOnShelf = page.locator(".doc-shelf .cci-badge-green");
if ((await readyOnShelf.count()) > 0) {
  throw new Error("ingest already complete on shelf before 02 capture");
}
await shot("02-upload-ingest-status.png");

releaseUpload();
await readyOnShelf.first().waitFor({ state: "visible", timeout: 30000 });
if ((await processingBadge.isVisible().catch(() => false)) && !(await page.locator(".docmsg-row .cci-badge-green").count())) {
  await page.locator(".docmsg-row .cci-badge-green").first().waitFor({ timeout: 15000 }).catch(() => {});
}
await shot("03-ingest-complete-shelf.png");

await page.unroute(/\/api\/sessions\/[^/]+\/documents$/);

const composer = page.locator("#composer-message");
await composer.fill("What is the refund window?");
await page.getByRole("button", { name: "Send" }).click();
await page.locator(".answer .ev-chip, .answer .answer-prose p").first().waitFor({ timeout: 45000 });
await shot("04-quick-answer-citations.png");

await composer.fill("Compare all documents and write a report on key policies");
await page.getByRole("button", { name: "Send" }).click();

const reportStage = page.locator(".report-msg .report-stage");
await reportStage.waitFor({ state: "visible", timeout: 20000 });
const proseDuring = page.locator(".report-msg .answer-prose");
const proseText = (await proseDuring.count()) ? (await proseDuring.innerText()).trim() : "";
if (proseText.length > 0) {
  throw new Error(`report markdown present during stage capture: ${proseText.slice(0, 40)}…`);
}
await shot("05-report-streaming-progress.png");

await page.locator(".report-msg .answer-prose h1, .report-msg .answer-prose p").first().waitFor({
  timeout: 90000,
});
await reportStage.waitFor({ state: "hidden", timeout: 15000 });
await shot("06-report-finished.png");

const priorSessionId = await page.evaluate(() => localStorage.getItem("docai.sessionId"));
if (!priorSessionId) throw new Error("missing docai.sessionId before New chat");

await page.getByRole("button", { name: "New chat" }).click();
await page.getByRole("heading", { name: "Ask your documents anything" }).waitFor({ timeout: 10000 });
await shot("07-new-chat-empty.png");

await page.getByRole("button", { name: "Toggle chats sidebar" }).click();
const priorLabel = priorSessionId.slice(0, 8);
const prior = page.locator(".chat-rail-item").filter({ hasText: priorLabel });
await prior.waitFor({ state: "visible", timeout: 10000 });
const docsWithFiles = page.waitForResponse(async r => {
  if (r.request().method() !== "GET" || !/\/api\/sessions\/[^/]+\/documents$/.test(r.url())) return false;
  if (!r.ok()) return false;
  if (!r.url().includes(priorSessionId)) return false;
  try {
    const body = await r.json();
    const rows = Array.isArray(body) ? body : body.documents ?? [];
    return rows.length > 0;
  } catch {
    return false;
  }
}, { timeout: 30000 });
const sessionWithMessages = page.waitForResponse(async r => {
  if (r.request().method() !== "GET") return false;
  if (!r.url().endsWith(`/api/sessions/${priorSessionId}`)) return false;
  if (!r.ok()) return false;
  try {
    const body = await r.json();
    return Array.isArray(body.messages) && body.messages.length > 0;
  } catch {
    return false;
  }
}, { timeout: 30000 });
await prior.click();
await Promise.all([docsWithFiles, sessionWithMessages]);
const activeSessionId = await page.evaluate(() => localStorage.getItem("docai.sessionId"));
if (activeSessionId !== priorSessionId) {
  throw new Error(`session switch failed: expected ${priorSessionId}, got ${activeSessionId}`);
}
if (await page.getByRole("heading", { name: "UI error" }).count()) {
  throw new Error("error boundary visible after reopening earlier chat");
}
await page.locator(".doc-shelf .doc-chip-name").first().waitFor({ state: "visible", timeout: 15000 });
await page.locator(".user-text").first().waitFor({ state: "visible", timeout: 15000 });
await shot("08-reopen-earlier-chat.png");

await browser.close();

const pairs = [
  ["02-upload-ingest-status.png", "03-ingest-complete-shelf.png"],
  ["05-report-streaming-progress.png", "06-report-finished.png"],
  ["07-new-chat-empty.png", "08-reopen-earlier-chat.png"],
];
for (const [a, b] of pairs) {
  const ha = await md5(path.join(outDir, a));
  const hb = await md5(path.join(outDir, b));
  if (ha === hb) {
    console.error(`MD5 collision: ${a} and ${b} both ${ha}`);
    process.exit(1);
  }
  console.log(`md5 ok ${a} ${ha.slice(0, 8)}… != ${b} ${hb.slice(0, 8)}…`);
}

console.log("done", outDir);