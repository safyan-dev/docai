#!/usr/bin/env bash
# CI security gate: dependency scan at HIGH+ / CVSS ≥ 7. See CONSTRAINTS.md.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

require() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "check-security: missing required tool: $1" >&2
    exit 2
  fi
}

require osv-scanner
require node

REPORT="$ROOT/osv-results.json"

echo "check-security: osv-scanner"
osv-scanner scan source -r . -f json --output-file "$REPORT" || true

echo "check-security: severity gate"
node "$ROOT/scripts/osv-gate.mjs" "$REPORT"

echo "check-security: OK"