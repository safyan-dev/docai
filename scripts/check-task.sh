#!/usr/bin/env bash
# Task-end gate: check-fast + coverage collection and ratchet. See CONSTRAINTS.md.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

require() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "check-task: missing required tool: $1" >&2
    exit 2
  fi
}

require node

"$ROOT/scripts/check-fast.sh"

OUT="$ROOT/coverage-task"
rm -rf "$OUT"

echo "check-task: unit tests with coverage"
dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj \
  --verbosity minimal \
  --collect:"XPlat Code Coverage" \
  --results-directory "$OUT"

echo "check-task: coverage ratchet"
node "$ROOT/scripts/coverage-ratchet.mjs" "$OUT"

echo "check-task: OK"