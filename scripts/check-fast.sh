#!/usr/bin/env bash
# Fast gate (~90s budget): build, unit tests, secrets. See CONSTRAINTS.md.
set -euo pipefail
ROOT="$(cd "$(dirname "$0")/.." && pwd)"
cd "$ROOT"

require() {
  if ! command -v "$1" >/dev/null 2>&1; then
    echo "check-fast: missing required tool: $1" >&2
    exit 2
  fi
}

require dotnet
require gitleaks

echo "check-fast: dotnet build"
dotnet build DocAI.slnx --verbosity minimal

echo "check-fast: unit tests"
dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj --verbosity minimal --no-build

echo "check-fast: gitleaks"
gitleaks dir . --redact --no-banner --config "$ROOT/.gitleaks.toml"

echo "check-fast: OK"