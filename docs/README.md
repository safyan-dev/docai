# DocAI documentation

## Active source of truth (V1)

| Document | Purpose |
|---|---|
| [`../spec/SPEC-docai-v1.md`](../spec/SPEC-docai-v1.md) | V1 requirements: workflows, success criteria, boundaries |
| [`../spec/capability-map.md`](../spec/capability-map.md) | Module ids, dependencies, build order |
| [`architecture.md`](architecture.md) | Two-path orchestration narrative (interview/demo) |

Confirmed product intent lives in the Project Agent Store (`docs/intent/docai.md` on the coordinator store), not duplicated here.

## Repository docs

| Document | Purpose |
|---|---|
| [`../README.md`](../README.md) | Quick start, configuration, run commands |

## Archive

Superseded BMAD/delegate-era artifacts (pre–V1 spec pivot) live in [`archive/legacy/`](archive/legacy/README.md). Do not treat them as active requirements.

## Workflow for changes

1. Edit `spec/` first (spec-driven development).
2. Update `docs/architecture.md` when orchestration or boundaries change.
3. Keep this index pointing at the active files only.