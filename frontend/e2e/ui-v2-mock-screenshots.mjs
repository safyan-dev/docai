/**
 * UI state screenshots with mocked /api (no Postgres). Proves layout only.
 * Usage: node e2e/ui-v2-mock-screenshots.mjs <outputDir>
 */
import { chromium } from "playwright";
import { spawn } from "node:child_process";
import { mkdir } from "node:fs/promises";
import path from "node:path";
import { fileURLToPath } from "node:url";

const root = path.dirname(fileURLToPath(import.meta.url));
const frontendRoot = path.join(root, "..");
const outDir = path.resolve(process.argv[2] ?? path.join(frontendRoot, "e2e-shots"));
const sessionId = "mock-session";
const base = "http://127.0.0.1:4173";

const json = body => ({
  status: 200,
  contentType: "application/json",
  body: JSON.stringify(body),
});

async function main() {
  await mkdir(outDir, { recursive: true });

  const server = spawn("npx", ["vite", "preview", "--host", "127.0.0.1", "--port", "4173"], {
    cwd: frontendRoot,
    stdio: "pipe",
    shell: true,
  });
  await new Promise(r => setTimeout(r, 2500));

  const browser = await chromium.launch();
  const page = await browser.newPage({ viewport: { width: 1280, height: 900 } });

  const sessions = [{ id: sessionId, summary: "Vendor review", createdAt: new Date().toISOString() }];

  const docsReady = [
    { id: "d1", name: "contract-a.md", chunks: 6, uploadedAt: new Date().toISOString(), status: "ready", error: null },
    { id: "d2", name: "contract-b.md", chunks: 5, uploadedAt: new Date().toISOString(), status: "ready", error: null },
  ];

  const docsMixed = [
    ...docsReady,
    { id: "d3", name: "pricing.xlsx", chunks: 0, uploadedAt: new Date().toISOString(), status: "processing", error: null },
  ];

  let docPayload = [];

  await page.route("**/api/**", async route => {
    const req = route.request();
    const url = req.url();
    if (url.endsWith("/api/sessions") && req.method() === "GET") return route.fulfill(json(sessions));
    if (url.endsWith("/api/sessions") && req.method() === "POST") return route.fulfill(json({ id: sessionId }));
    if (url.includes(`/api/sessions/${sessionId}`) && !url.includes("/documents") && !url.includes("/report") && req.method() === "GET") {
      return route.fulfill(json({ id: sessionId, messages: [], summary: "Vendor review" }));
    }
    if (url.includes(`/api/sessions/${sessionId}/documents`) && req.method() === "GET") {
      return route.fulfill(json(docPayload));
    }
    return route.fulfill({ status: 404, body: "unmocked" });
  });

  await page.addInitScript(id => localStorage.setItem("docai.sessionId", id), sessionId);

  docPayload = docsReady;
  await page.goto(base);
  await page.waitForTimeout(1200);
  await page.screenshot({ path: path.join(outDir, "02-home-docs-ready.png"), fullPage: true });

  docPayload = docsMixed;
  await page.reload();
  await page.waitForTimeout(1200);
  await page.screenshot({ path: path.join(outDir, "03-ingest-progress-shelf.png"), fullPage: true });

  await browser.close();
  server.kill("SIGTERM");
  console.log("Wrote mock UI shots to", outDir);
}

main().catch(err => {
  console.error(err);
  process.exit(1);
});