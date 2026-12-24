#!/usr/bin/env node
// Exit 0: at or above baseline; 1: regression; 2: bad inputs or unreadable report.
import { readFileSync, readdirSync, statSync } from 'node:fs';
import { join, dirname } from 'node:path';
import { fileURLToPath } from 'node:url';

const root = join(dirname(fileURLToPath(import.meta.url)), '..');
const baselinePath = join(root, 'scripts', 'coverage-baseline.json');

const findCobertura = (dir) => {
  let found;
  const walk = (p) => {
    for (const name of readdirSync(p)) {
      const full = join(p, name);
      const st = statSync(full);
      if (st.isDirectory()) walk(full);
      else if (name === 'coverage.cobertura.xml') found = full;
    }
  };
  walk(dir);
  return found;
};

const arg = process.argv[2];
if (!arg) {
  console.error('usage: node scripts/coverage-ratchet.mjs <coverage-output-dir>');
  process.exit(2);
}

const cobertura = findCobertura(arg);
if (!cobertura) {
  console.error('coverage-ratchet: no coverage.cobertura.xml under', arg);
  process.exit(2);
}

let baseline;
try {
  baseline = JSON.parse(readFileSync(baselinePath, 'utf8'));
} catch {
  console.error('coverage-ratchet: cannot read', baselinePath);
  process.exit(2);
}

const xml = readFileSync(cobertura, 'utf8');
const rootMatch = xml.match(/^<coverage[^>]*line-rate="([^"]+)"[^>]*branch-rate="([^"]+)"/m);
const docaiMatch = xml.match(/<package name="DocAI"[^>]*line-rate="([^"]+)"[^>]*branch-rate="([^"]+)"/);
if (!rootMatch || !docaiMatch) {
  console.error('coverage-ratchet: could not parse cobertura metrics');
  process.exit(2);
}

const tol = Number(baseline.tolerance ?? 0.005);
const actual = {
  solution: { line: Number(rootMatch[1]), branch: Number(rootMatch[2]) },
  DocAI: { line: Number(docaiMatch[1]), branch: Number(docaiMatch[2]) },
};

const failures = [];
for (const key of ['solution', 'DocAI']) {
  for (const dim of ['line', 'branch']) {
    const floor = baseline[key][dim] - tol;
    const got = actual[key][dim];
    if (got < floor) {
      failures.push(
        `${key} ${dim}: ${(got * 100).toFixed(1)}% < floor ${(floor * 100).toFixed(1)}% (baseline ${(baseline[key][dim] * 100).toFixed(1)}% − ${(tol * 100).toFixed(1)}% tolerance)`,
      );
    }
  }
}

const pct = (n) => `${(n * 100).toFixed(1)}%`;
console.log(
  `coverage-ratchet: solution ${pct(actual.solution.line)}/${pct(actual.solution.branch)}; DocAI ${pct(actual.DocAI.line)}/${pct(actual.DocAI.branch)}`,
);

if (failures.length) {
  for (const f of failures) console.error('coverage-ratchet: FAIL', f);
  process.exit(1);
}
process.exit(0);