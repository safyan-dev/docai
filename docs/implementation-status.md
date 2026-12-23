# DocAI — Implementation Status

**Status:** DRAFT — verified against `main` on 2026-12-22; suite re-verified 2026-12-23 after T-30; updated 2026-12-23 for T-19
**Suite state:** 255 unit tests + 65 integration tests (T-19 adds 6 unit + 2 integration); all green on the T-19 branch.
**Commit of record:** `9a57b54` (Merge PR #21 — T-20).

## 1. How to read this document

This is the living inventory of what is built. BMAD agents update §3–§5 as they complete work. Test cases are T-01..T-33 from the approved MVP plan; 21 of 33 are merged.

## 2. Implemented and working (verified)

### Test floor & foundations (merged)

| Test case | What it proved | Key files |
|---|---|---|
| T-00 (scaffolding) | Solution, xUnit projects, shared fakes (`FakeChatClient`/`FakeEmbeddingClient`), integration fixture | `DocAI.slnx`, `tests/DocAI.UnitTests`, `tests/DocAI.Contracts/Fakes.cs`, `tests/DocAI.IntegrationTests/DocAIApp.cs` |
| T-01 | Chunker correctness (sizes, overlap, boundaries, edge inputs) | `backend/Documents/TokenChunker.cs` |
| T-02 | Prompt builder invariants (KV-cache-identical system prompt, ordering, citations) | `backend/Rag/RagPromptBuilder.cs` |
| T-03 | Memory + compaction (8-turn threshold, fold-4, summary merge) | `backend/Memory/*` |
| T-04 | Pipeline event contract (Trace→Token×N→Done, usage, cancellation) | `backend/Rag/RagPipeline.cs`, `RagEvent.cs` |
| T-05 | Ingestion service extraction + upload validation lifecycle | `backend/Documents/DocumentIngestionService.cs`, `POST/GET/DELETE /api/docs` |
| T-06 | Scoped retrieval (document/collection scope param through search, retriever, chat) | `backend/Search/IVectorSearch.cs`, `backend/Rag/DocumentRetriever.cs` |
| T-07 | Sessions persist to Postgres and survive restart | `backend/Memory/DbConversationSessionStore.cs`, `chat_sessions`/`chat_messages` |
| T-08 | EF migrations replace `EnsureCreated`; clean apply on empty DB | `backend/Migrations/20261222135729_InitialCreate`, `backend/data/DatabaseInitializer.cs` |
| T-09 | Chat client tool-calling + JSON mode (contract-tested vs stub HTTP) | `backend/Llm/OpenAiCompatibleChatClient.cs`, `IChatClient` |

### Delegation loop (merged)

| Test case | What it proved | Key files |
|---|---|---|
| T-10 | Plan schema + typed validation (unknown tool/agent, dangling deps, cycles, bounds, malformed JSON) | `backend/Orchestration/PlanSchema.cs` |
| T-11 | Planner: NL task → validated plan (JSON mode), `POST /api/tasks`, plan store | `backend/Orchestration/Planner.cs`, `DbPlanStore`/`IPlanStore` |
| T-12 | Approval state machine: draft→awaiting_approval→approved/discarded, immutability, validator gate | `backend/Orchestration/PlanStateMachine.cs` |
| T-13 | Run persistence + worker: plans/runs/agent_executions tables + migration, CAS claim, restart recovery (orphaned running→failed), cancel, `GET /api/runs(/:id)`, approval/submit/discard endpoints | `backend/Orchestration/RunWorker.cs`, `DbRunStore`, `backend/data/` entities, `Migrations/...AddPlansAndRuns` |
| T-14 | Per-run event hub + SSE: snapshot-then-live, bounded replay, monotonic sequence, isolation | `backend/Monitoring/EventHub.cs`, `GET /api/runs/{id}/events` |
| T-15 | Tool registry: allowlist enforcement, call logging, structured errors; read-only catalog | `backend/Tools/*` |
| T-16 | Sequential step runner: strict order, context chaining (step N output in step N+1's prompt), fail-fast, `RealStepExecutor` | `backend/Orchestration/StepRunner.cs`, `RealStepExecutor.cs` |
| T-17 | Retry policy: per-step MaxAttempts/BackoffSeconds, `step.retrying` events, prior-failure feedback into the retry prompt, fail-fast with the LAST error | `backend/Orchestration/StepRunner.cs`, `RetryPolicy` in `PlanSchema.cs` |
| T-18 | Bounded parallel ready-set: steps whose dependencies all succeeded run concurrently (cap injectable, default 3 per D-03), dependents wait for the next wave, retry semantics preserved per step, fail-fast skips remaining, monotonic `run.progress` | `backend/Orchestration/StepRunner.cs` |
| T-19 | Cancel at the step boundary: `POST /api/runs/{id}/cancel` CAS-transitioned the run and fires a per-run abort signal (`RunCancellationRegistry`) that cancels the in-flight attempt's token — partial result discarded, row settles `skipped`, no new step/wave/retry starts, no deliverable, no completed-run token write, `run.cancelled` event published exactly once; second cancel keeps the 409 (idempotent store no-op); cancel during a parallel wave aborts every in-wave attempt; cancel during backoff starts no retry. Semantics recorded as D-19 (PROPOSED). One T-13 assertion was refined (`Cancel_RunningRun_...`: in-flight row now `skipped`, not committed-`succeeded`) | `backend/Orchestration/StepRunner.cs`, `RunCancellationRegistry.cs`, `RunWorker.cs`, `backend/Program.cs` |
| T-20 | Consolidation → deliverable: report with per-claim citations, verification legend, `deliverables` table + migration, download endpoint | `backend/Orchestration/DeliverableBuilder.cs`, `DbDeliverableStore`, `Migrations/...AddDeliverables` |
| T-21 | Citation verifier: resolvable citations, conservative Verified, Unverified reasons, Conflicting quotes — deterministic, no LLM | `backend/Guardrails/CitationParser.cs`, `CitationVerifier.cs`, `Claim.cs` |
| T-22 | Injection defenses: heuristic scanner at ingest + data-fenced prompt builder | `backend/Guardrails/InjectionScanner.cs`, `GuardedPromptBuilder.cs` |
| T-24 | Frontend workspace shell: Ask/Delegate/Review modes, hash routing, left rail, drawer, zero new deps | `frontend/src/components/*`, `frontend/src/state/workspaceReducer.js` |

### Endpoint surface (live)

`GET/POST/DELETE /api/docs`, `GET /api/docs/{id}/chunks`, `POST /api/chat` (SSE), `POST /api/tasks`, `POST /api/plans/{id}/submit|approve|discard|runs`, `GET /api/runs[?status]`, `GET /api/runs/{id}`, `POST /api/runs/{id}/cancel`, `GET /api/runs/{id}/events` (SSE), `GET /api/runs/{id}/deliverable`, `GET /api/runs/{id}/deliverable/download`, `GET /health`.

### Evaluation harness (merged)

| Test case | What it proved | Key files |
|---|---|---|
| T-30 | Golden-set eval harness: 15 answerable + 3 no-answer cases over `sample-faq.md`; deterministic post-conditions (citation resolution/presence, refusal + zero fabricated citations, quoted spans) as pure unit-tested functions; hit@4/MRR/false-retrieval metrics from trace sources; threshold + baseline regression gates; offline lane (in-process backend, Testcontainers Postgres, `FakeChatClient`/TF-IDF `FakeEmbeddingClient`, no LLM calls) exits 0 end-to-end; live lane uses real Gemini | `evals/golden/golden-set.json`, `evals/DocAI.Evals/*`, `evals/baseline.json`, `tests/DocAI.UnitTests/EvalHarnessTests.cs` |

## 3. In flight — completed by agents but NOT merged (preserved)

| Test case | Branch | Content |
|---|---|---|
| T-17 Retry policy | `cc/you-are-implementing-test-case-21` | Step retry with error feedback, `step.retrying` events |
| T-25 Ask upgrades | `cc/you-are-implementing-test-case-22` | Scope chip + evidence chips in ChatView |
| T-26 Delegate composer | `cc/you-are-implementing-test-case-23` | Task composer + editable plan cards |

These were built test-first against the same suite and were awaiting PR merge when implementation was paused. Proposed disposition: D-15 (merge after docs review).

## 4. Not started

- ~~**T-18** Bounded parallel ready-set (cap 2–3)~~ — implemented (see §2)
- **T-19** Cancel at step boundary
- ~~**T-23** Token/cost rollups (durations, cost estimate)~~ — implemented (branch pending merge): `durationMs` on runs and executions derived from the persisted timestamps at mapping time, `estimatedCostUsd` from a `CostEstimate` per-model price table (estimate only, FR-07.5); no schema change
- **T-27** Run monitor timeline (frontend)
- **T-28** Review findings + deliverable viewer (frontend)
- **T-29** Trust & edge states (frontend)
- **T-31** Red-team injection suite (behavioral, real LLM)
- **T-32** E2E showcase scenarios (contract comparison etc.)
- ~~**T-33** CI workflows (`ci.yml` LLM-free per commit, `nightly.yml` eval gates)~~ — implemented (`.github/workflows/ci.yml` + `.github/workflows/nightly.yml`; see KI-02; red-team/scenarios wiring stubbed with TODOs pending T-31/T-32)

## 5. Known issues and technical debt

| ID | Issue | Severity | Notes |
|---|---|---|---|
| KI-01 | **Flaky integration tests on main (timing races in worker completion):** (a) `SequentialRunTests.SequentialRun_CompletesInPlanOrder_...` — T-20's `deliverable` event races the event-sequence assertion that ends at `run.completed`; (b) `RunPersistenceTests.ApprovedPlan_RunLifecycle_...` — intermittently reads `promptTokens = 0` despite `CompleteRunAsync` writing status+tokens atomically (stale-read/claim race under test timing). Both come and go between runs; neither is caused by the DocAI rename (verified textual-only change) | Medium — intermittent CI breakers | Remediation: (a) include `deliverable` in the expected sequence (D-14 PROPOSED); (b) root-cause the read path (GET run detail) for stale reads under worker writes |
| KI-02 | ~~**No CI**~~ **CI exists (T-33, GitHub Actions — Q-08 confirmed):** `.github/workflows/ci.yml` runs on every push/PR to main — solution build + unit tests + Testcontainers integration tests + frontend build + the offline golden-set eval gate; it never calls a real LLM (constitution §3). `.github/workflows/nightly.yml` runs off-peak (20:07 UTC) + manual dispatch — `evals-offline` (deterministic structural gate, no secret) and `evals-live` (golden `--live` eval against real Gemini behind a `GEMINI_API_KEY` repo-secret guard; eval reports uploaded as artifacts). Red-team `--redteam --live` and scenarios `--scenarios` wiring is stubbed with TODOs pending T-31/T-32; red-team zero-compliance is a hard gate once wired. **Remains (user action):** branch-protection rules (required checks, required status) cannot be configured by agents — enable them on `safyan-dev/docai` to enforce the CI lane; also add the `GEMINI_API_KEY` repo secret for the nightly live lane | High for multi-agent work | T-33 |
| KI-03 | Planner quality unmeasured — the product's riskiest assumption (A-02) has never been tested with real tasks | High | Phase-0 spike (D-13 PROPOSED) |
| KI-04 | Injection defenses are structural only — behavioral compliance against real Gemini untested (A-04) | High for trust claims | T-31 |
| KI-05 | Tool-call history is not persisted at tool-call granularity (in-memory registry log + SSE events; no `tool_calls` table) — audit drill-down may not survive restarts | Medium | Architecture planned the table; never scheduled ❓ |
| KI-06 | `RealStepExecutor` agent prompts are first-cut (basic instruction + context assembly); retrieval for steps uses direct store calls rather than always going through the tool registry | Medium | Documented seam; quality unknown until evals |
| KI-07 | Security debt: CORS `AllowAnyOrigin`, no auth, no rate limits — acceptable only under the single-user local constraint (A-06) | Medium (scoped) | Deferred by decision |
| KI-08 | Frontend Review/Delegate views are placeholders (T-24); chats lost on reload still true client-side (server persistence exists, rehydration not wired) | Medium | T-25/26 in-flight; T-27..29 pending |
| KI-09 | `docs/` did not exist until this documentation phase — agents operated from conversation memory + the plan file | Process debt | This artifact set is the fix |
| KI-10 | Migration snapshot contains `MigrationEmbeddingDimensions.cs` helper (dimension juggling from early test setup) — worth review when PDF/DOCX or schema changes resume | Low | Cosmetic |
| KI-11 | **DocAI rename asymmetry:** the three in-flight branches (T-17/T-25/T-26) still carry `RagLab.*` namespaces and `RagLab.slnx` references; merging them needs a mechanical namespace reconciliation first (D-15 note). GitHub repository is now `safyan-dev/docai` (remote updated 2026-12-22). | Low | Decision D-16 |

## 6. Contradictions with product requirements

| Where | Contradiction | Disposition |
|---|---|---|
| FR-01.4 "common document formats" vs implementation (`.txt`/`.md` only) | Requirement wording broader than the approved deferral | Amend requirement (recommended) or schedule PDF/DOCX |
| FR-01.2 collections — planned in architecture, never scheduled or built | Silent gap | Schedule (new test case) or amend FR-01 |
| FR-03.2 "determine whether task requires RAG, one agent, or multiple agents" vs Planner always producing a multi-step plan | No trivial-task router | Decide: accept flat-plan-only for MVP or schedule router |
| FR-07.5 costs — tokens tracked, USD cost estimate absent | Requirement says "execution costs" | Amend to "token consumption (cost estimate Phase 2)" or schedule T-23 extension |

## 7. Resume criteria (per project-constitution §4)

1. The seven foundational artifacts reviewed and marked CONFIRMED by the human owner.
2. Open questions answered or explicitly deferred (see below).
3. PROPOSED decisions D-13/D-14/D-15 approved or amended.
4. Remediation backlog created from §5/§6 and merged into the test-case catalog.

## 8. Open questions requiring human decisions

| ID | Question |
|---|---|
| Q-01 | Merge the three in-flight branches now (D-15) or hold them until after remediation planning? |
| Q-02 | Add `collections` to the MVP (new test case) or amend FR-01.2 out of MVP? |
| Q-03 | What counts as a "sensitive operation" requiring human approval beyond plan approval (FR-06.6)? |
| Q-04 | What should happen when a document is deleted while a run referencing it is in progress (currently: dependency on plan-time InputScope; behavior requires investigation)? |
| Q-05 | FR-01.4: amend requirement to text-only MVP, or schedule PDF/DOCX now? |
| Q-06 | FR-03.2: is a trivial-task router (direct RAG answer instead of a plan) in MVP scope? |
| Q-07 | Persist `tool_calls` at tool-call granularity (KI-05) — schedule now or accept SSE-only audit for MVP? |
| Q-08 | Approve CI provider: GitHub Actions assumed (T-33) — confirm. |
