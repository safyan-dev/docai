# Capability Map: DocAI V1

**Status:** PROPOSED (Phase 0 — awaiting human review before Plan/Implement)  
**Source intent:** Project store `docs/intent/docai.md` (confirmed 2026-12-24)  
**Module specs:** `spec/SPEC-docai-v1.md` (monolithic V1 spec; modules below are build slices)

## Modules

| Module id | Responsibility | Depends on |
|---|---|---|
| `ingest` | Accept up to 5 non-video documents per chat; parallel per-document extract → chunk → embed → index; attach docs to session; surface per-file ready/failed status | — |
| `chat-ask` | Classify “quick ask” requests; scoped retrieval over session documents; streamed cited answer (no verifier chain) | `ingest` |
| `report-pipeline` | Classify report/analyze/compare intents; fixed orchestration: fan-out document workers → verifier (claims vs sources) → writer (synthesis/report with citations) | `ingest` |
| `sessions-ui` | Chat-first UI: session list + reopen, centered composer, upload affordances, progress for ingest and report path, citation/evidence inspection; no plan-approval or delegate mode chrome | `ingest`, `chat-ask`, `report-pipeline` |

**Shared backend concerns** (not separate modules — live inside the rows above):

- Postgres + `pgvector`, EF migrations, Gemini OpenAI-compatible LLM seam, injection heuristics at ingest, session/message persistence.

## Build order

```
ingest → chat-ask ──┐
                    ├──→ sessions-ui
ingest → report-pipeline ──┘
```

1. **`ingest`** — Without indexed, session-scoped documents nothing else is trustworthy.
2. **`chat-ask`** and **`report-pipeline`** — Can proceed in parallel once `ingest` exposes session-bound document sets and status; `report-pipeline` may reuse retrieval/tools from `chat-ask` but does not require the ask UI path to ship first.
3. **`sessions-ui`** — Integrates both request paths and makes upload → ready → ask obvious (UX bar from intent).

## Why four modules (not fewer)

- **Ingest** and **ask** are independently testable (upload + RAG citation) without the multi-stage report pipeline.
- **Report pipeline** is a distinct orchestration story (interview demo: parallelism + verifier + writer) and must not be folded into “just more chat.”
- **Sessions UI** is the product surface; keeping it last avoids building chrome before contracts exist.

## Out of map (V1 intent)

- Public/developer API, webhooks, batch jobs
- LLM-generated execution plans and user approval gates (legacy DocAI constitution — archived)
- Multi-user auth, SLAs, compliance certification, scale benchmarks
- Video/audio ingest, Reducto-class proprietary parsing

## Traceability

| Module id | Primary spec sections |
|---|---|
| `ingest` | SPEC § Workflows (Ingest), § Success Criteria (ingest), § Project Structure (`backend/Documents/`) |
| `chat-ask` | SPEC § Workflows (Quick ask), § User Stories (ask) |
| `report-pipeline` | SPEC § Workflows (Report / analyze), `docs/architecture.md` |
| `sessions-ui` | SPEC § User Stories (UX), § Workflows (session lifecycle), § Project Structure (`frontend/`) |