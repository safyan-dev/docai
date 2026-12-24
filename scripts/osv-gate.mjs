#!/usr/bin/env node
// Exit 0: no HIGH+ deps; 1: blocking vulns; 2: unreadable report.
import { readFileSync } from 'node:fs';

const file = process.argv[2];
if (!file) {
  console.error('usage: node scripts/osv-gate.mjs <osv-scanner.json>');
  process.exit(2);
}

const blocking = [];
const labelBlock = new Set(['HIGH', 'CRITICAL']);

try {
  const report = JSON.parse(readFileSync(file, 'utf8'));
  if (!Array.isArray(report?.results)) throw new Error('missing results');
  for (const result of report.results) {
    for (const pkg of result.packages ?? []) {
      const name = pkg.package?.name ?? '?';
      const version = pkg.package?.version ?? '?';
      for (const group of pkg.groups ?? []) {
        const sev = group.max_severity;
        const cvss = Number(sev);
        if (!Number.isNaN(cvss) && cvss >= 7.0) {
          blocking.push({ name, version, detail: `CVSS ${sev}`, ids: group.ids });
        }
      }
      for (const vuln of pkg.vulnerabilities ?? []) {
        const label = vuln.database_specific?.severity;
        if (labelBlock.has(label)) {
          blocking.push({ name, version, detail: label, ids: vuln.id ? [vuln.id] : [] });
        }
      }
    }
  }
} catch {
  console.error('osv-gate: unreadable or incomplete osv-scanner JSON');
  process.exit(2);
}

const uniq = new Map();
for (const b of blocking) {
  const key = `${b.name}@${b.version}:${b.detail}`;
  if (!uniq.has(key)) uniq.set(key, b);
}

console.log(`osv-gate: ${uniq.size} blocking (CVSS ≥ 7 or HIGH/CRITICAL)`);
for (const b of uniq.values()) {
  console.log(`  - ${b.name}@${b.version} (${b.detail})`);
}
process.exit(uniq.size ? 1 : 0);