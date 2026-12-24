# Agent guide

Read [CONSTRAINTS.md](CONSTRAINTS.md) before writing code. Do not weaken it to make a change pass.

## Architecture

V1 system shape, two-path orchestration (quick ask vs report), and module map: **[docs/architecture.md](docs/architecture.md)**.

Spec and tasks: `spec/SPEC-docai-v1.md`, `tasks/plan.md`, `tasks/todo.md`.

## Module map (where code lives)

| Module | Path | Agent context |
|--------|------|----------------|
| HTTP | `backend/Api/` | `backend/Api/CONTEXT.md` |
| Persistence | `backend/Data/` | `backend/Data/CONTEXT.md` |
| Ingest | `backend/Documents/` | `backend/Documents/CONTEXT.md` |
| Search / scope | `backend/Search/` | `backend/Search/CONTEXT.md` |
| Quick ask | `backend/Rag/` | `backend/Rag/CONTEXT.md` |
| Report pipeline | `backend/Orchestration/` | `backend/Orchestration/CONTEXT.md` |
| Sessions + deliverables | `backend/Memory/` | `backend/Memory/CONTEXT.md` |
| Citations / injection | `backend/Guardrails/` | `backend/Guardrails/CONTEXT.md` |
| LLM clients | `backend/Llm/` | `backend/Llm/CONTEXT.md` |
| Tools | `backend/Tools/` | `backend/Tools/CONTEXT.md` |
| UI | `frontend/src/sessions-ui/` | `frontend/src/sessions-ui/CONTEXT.md` |
| Eval harness | `evals/DocAI.Evals/` | `evals/DocAI.Evals/CONTEXT.md` |

Tests mirror backend areas under `tests/DocAI.UnitTests/<Module>/` and `tests/DocAI.IntegrationTests/<Module>/`.

## Checks

- Fast loop: `./scripts/check-fast.sh`
- Task / coverage: `./scripts/check-task.sh`
- Integration: `dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj`
- Offline scenarios: `dotnet run --project evals/DocAI.Evals -- --scenarios --offline`