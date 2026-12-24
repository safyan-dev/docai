# Constraints

Last reviewed: 2026-12-24 by Safyan

## Floor (always enforced, no setup required)

- No new suppression comments: `@ts-ignore`, `eslint-disable`, `# noqa`, `# type: ignore`
- No unimplemented stubs: `throw new Error("Not implemented")`, empty `catch {}`
- No skipped or deleted tests without a reason in the commit message
- No secrets in source (tracked files and paths scanned by gitleaks; build outputs excluded via `.gitleaks.toml`)
- This file does not get weakened to make a change pass

## Enforced with numbers

| Dimension | Rule | Checked by | Runs at |
|-----------|------|-----------|---------|
| Build | Solution builds with zero errors | `dotnet build DocAI.slnx` | every edit (`check-fast`), CI |
| Unit tests | All unit tests pass | `dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj` | every edit (`check-fast`), CI |
| Coverage | Solution line/branch and `DocAI` assembly line/branch must not fall more than **0.5%** below `scripts/coverage-baseline.json` (unit-test cobertura scope) | `./scripts/check-task.sh` (local); `node scripts/coverage-ratchet.mjs coverage-ci` after unit tests | task end, CI |
| Security: secrets | No secrets in repository paths scanned | `gitleaks dir . --redact --no-banner --config .gitleaks.toml` | every edit (`check-fast`), CI |
| Security: dependencies | No dependency findings at **CVSS ≥ 7.0** or labeled **HIGH** / **CRITICAL** | `./scripts/check-security.sh` (`osv-scanner` + `node scripts/osv-gate.mjs`) | CI |

Per-commit CI (`.github/workflows/ci.yml`) still runs integration tests, frontend build, and the offline eval harness; those gates are unchanged. The nightly workflow may call live LLM APIs when `GEMINI_API_KEY` is set; per-commit CI does not.

## Measured, not yet enforced

| Metric | Today | Direction |
|--------|-------|-----------|
| Solution coverage (unit run, line / branch) | 36.9% / 48.0% | must not fall |
| `DocAI` backend assembly (unit run, line / branch) | 46.9% / 55.3% | must not fall |
| Frontend JS test coverage | none (no frontend test runner yet) | must not fall once baseline exists |
| Performance (LCP, CLS, bundle) | not measured | — |
| Accessibility (axe) | not measured | — |
| Architecture boundaries | not measured | — |

Baseline source of truth for ratchets: `scripts/coverage-baseline.json` (recorded 2026-12-24). Update that file only when coverage **improves** and you intend to lock the new floor.

## Exceptions

| ID | Rule | Path | Reason | Owner | Expires |
|----|------|------|--------|-------|---------|