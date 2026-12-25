/**
 * Live browser captures against Vite (5173) + API on 5080 (E2eHost with fakes).
 * Requires: E2eHostRunner, `npx vite --host 127.0.0.1 --port 5173`
 */
import { chromium } from "playwright";
import { mkdir, writeFile } from "node:fs/promises";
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

await page.goto(base);
await page.waitForTimeout(2000);
await shot("01-home-empty.png");

await page.getByText("Upload documents", { exact: true }).waitFor({ timeout: 10000 });

const sample =
  process.env.SAMPLE_FAQ ??
  path.resolve(path.dirname(fileURLToPath(import.meta.url)), "..", "..", "sample-faq.md");
const fileInput = page.locator(".home-upload input[type='file']");
await fileInput.setInputFiles(sample);
await page.waitForTimeout(1500);
await shot("02-upload-ingest-status.png");

await page.waitForSelector(".cci-badge-green:has-text('Ready')", { timeout: 30000 });
await shot("03-ingest-complete-shelf.png");

const composer = page.locator("#composer-message");
await composer.fill("What is the refund window?");
await page.getByRole("button", { name: "Send" }).click();
await page.waitForSelector(".answer .ev-chip, .answer-prose", { timeout: 45000 });
await page.waitForTimeout(2000);
await shot("04-quick-answer-citations.png");

await composer.fill("Compare all documents and write a report on key policies");
await page.getByRole("button", { name: "Send" }).click();
await page.waitForSelector(".report-stage", { timeout: 15000 });
await page.waitForTimeout(800);
await shot("05-report-streaming-progress.png");

await page.waitForSelector(".report-msg .answer-prose", { timeout: 90000 });
await page.waitForTimeout(1500);
await shot("06-report-finished.png");

await page.getByRole("button", { name: "New chat" }).click();
await page.waitForTimeout(1000);
await shot("07-new-chat-empty.png");

await page.getByRole("button", { name: "Earlier chats" }).click();
await page.getByRole("option").nth(1).click().catch(async () => {
  await page.locator(".session-menu-item").nth(1).click();
});
await page.waitForTimeout(2000);
await shot("08-reopen-earlier-chat.png");

await browser.close();
console.log("done", outDir);