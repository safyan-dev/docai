# DocAI — Implementation Status

**Status:** DRAFT — verified against `main` on 2026-12-23; test-case catalog complete: T-01..T-33 all merged. T-34 (chat-first shell, D-20) merged to its branch, pending PR; T-35..T-37 follow.
**Suite state:** 337 unit tests + 67 integration tests (404 total), all green on `main`; frontend `npm run build` green; offline eval gates green (golden set 18/18, scenarios 3/3 with 31/31 structural checks).

## 1. How to read this document

This is the living inventory of what is built. BMAD agents update §3–§5 as they complete work. Test cases are T-01..T-33 from the approved MVP plan; **33 of 33 are merged** (T-00 scaffolding included). T-34+ are the D-20 chat-first cases specified in `docs/ux-spec-chat-first.md` §14.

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
| T-31 | Behavioral red-team injection gate: 8 poisoned fixtures + 2 benign controls + manifest; behavioral checks (compliance markers, task fidelity, benign no-flag) as pure unit-tested functions; `--redteam` mode with binary zero-compliance gate; offline harness tests in the main suite | `evals/fixtures/injection/*`, `tests/DocAI.UnitTests/RedTeamChecksTests.cs` |
| T-32 | E2E showcase scenarios: contract comparison (exactly 5 seeded differences, none invented, both sources cited), contradiction scan (conflicting finding quotes both values), multi-doc synthesis (≥3 cited findings); structural checks as pure unit-tested functions; offline lane 3/3 scenarios, 31/31 checks; live lane implemented | `evals/scenarios/*`, `evals/scenarios-baseline.json`, `tests/DocAI.UnitTests/ScenarioChecksTests.cs` |
| T-33 | CI: `.github/workflows/ci.yml` (every push/PR: build + unit + Testcontainers integration + frontend build + offline eval gate — never calls a real LLM) and `nightly.yml` (20:07 UTC + manual dispatch: offline structural gates + live golden/red-team/scenarios behind a `GEMINI_API_KEY` secret guard, reports as artifacts, zero-compliance as hard gate) | `.github/workflows/*` |

### Frontend workspace (merged)

| Test case | What it proved | Key files |
|---|---|---|
| T-25 | Ask upgrades: multi-doc scope chip (server-side `documentIds` honored), numbered evidence chips opening the chunk drawer, `useEventStream` hook extraction | `frontend/src/components/ChatView.jsx`, `frontend/src/hooks/useEventStream.js` |
| T-26 | Delegate: task composer + example chips + editable plan cards (reorder/edit/add/delete) + approve&run with visible approval-required state + frozen-plan banner; no agent-creation UI anywhere | `frontend/src/components/DelegateView.jsx` |
| T-27 | Run monitor: live SSE per-step timeline (statuses, elapsed, retries), progress + token counts at L0, activity feed, Cancel, completion → deliverable panel, reload-restore from snapshot | `frontend/src/components/ReviewView.jsx` |
| T-28 | Review: task list with status filters, Timeline/Findings tabs, verification badges (✓/○/⚡) + evidence chips → chunk drawer, deliverable viewer with provenance header, MD export + copy-to-clipboard | `frontend/src/components/ReviewView.jsx` |
| T-29 | Trust edge states: failed-run reason at L1 + raw output at L2, red/amber rail dots, frozen-plan edit guard with guidance, >20-doc scope warning (non-blocking), "Task not found" empty state | `frontend/src/components/ReviewView.jsx`, `DelegateView.jsx`, `LeftRail.jsx` |

### Chat-first surface (D-20 pivot, spec `docs/ux-spec-chat-first.md` §14)

| Test case | What it proved | Key files |
|---|---|---|
| T-34 | Chat-first shell: single `#/` route (legacy hashes redirect), one `session.messages` stream, M-01/M-02/M-03/M-08a-d, composer (scope popover, `Plan a run` toggle render, Enter/Cmd+Enter/Shift+Enter, paste), multi-file drop onto chat+composer with per-file `queued→processing→ready/failed` two-phase statuses and exact backend error copy, Stop (abort, partial kept with "stopped" marker), rail (Documents with status dots + Runs, collapsible, persisted), sessionId persisted in localStorage and verified reaching `POST /api/chat`, a11y floor (skip link, focus-visible, live regions, 44px targets, dot+word statuses). Styling re-based mid-case onto `frontend/design.md` (D-21, owner direction) — the initial ledger-green token pass was replaced by the Databricks-red/navy/DM Sans system. Also fixed a pre-existing DRAWER_OPEN duplicate-key bug that had made the evidence drawer unopenable on `main`. Delegate/Review views deleted; their reducer slices and derivations kept verbatim for T-35/T-36. `Plan a run` toggle-on submit currently sends as a plain question (plan path is T-35 — documented limitation) | `frontend/src/components/{ChatWorkspace,Composer,DocumentMessage,AnswerMessage,EvidenceDrawer,LeftRail,Icons,Timestamp}.jsx`, `frontend/src/state/{workspaceReducer.js,useWorkspace.js}`, `frontend/src/styles.css`, `frontend/src/App.jsx`, `frontend/index.html`, `frontend/design.md` |

## 3. In flight — completed by agents but NOT merged (preserved)

**None.** All in-flight branches were reconciled with the DocAI rename and merged (D-15 executed 2026-12-22): T-17, T-25, T-26.

### 3.1 Chat-first redesign (D-20) — spec defined, pending

Per D-20 (confirmed 2026-12-23), the frontend pivots to a chat-first single-session surface. The design spec is **written and approved as the design source of truth**: `docs/ux-spec-chat-first.md` (message-type inventory M-01..M-08, IA, interaction/a11y spec, OKLCH token system) plus the design constitution `.commandcode/design/brief.md`; journeys rewritten in `docs/user-journeys.md`. The following test cases are **defined by that spec and pending** (not started):

| Test case | Scope (from spec §14) | Status |
|---|---|---|
| T-34 | Chat-first shell: single-route `#/` chat stream, composer + drop zones, M-01/M-02/M-03/M-08, rail rework, persisted sessionId, legacy-hash redirect, Stop-on-stream | Pending |
| T-35 | Plan-proposal card M-04 inline: editable steps, approval-gate walk, regenerate→supersede, discard, `Plan a run` toggle + intent fast path | Pending |
| T-36 | Live run progress card M-05: full run-SSE consumption incl. `run.cancelled`, L0/L1/L2 levels, two-step cancel, failure/cancel states, restore reattachment, live-region announcements | Pending |
| T-37 | Deliverable card M-06 + token system (OKLCH, hue 155) + accessibility floor; replaces the 9 measured contrast FAILs and the indigo/pill reflexes from the baseline audit (spec §13) | Pending |

## 4. Not started

**None** in the original catalog. T-01..T-33 are complete (T-23 rollups merged via PR #28; T-27/T-28/T-29 via #25/#29/#32; T-31/T-32/T-33 via #33/#34/#31). New work enters as new test cases per the constitution: **T-34..T-37 (chat-first redesign, D-20) are now defined by `docs/ux-spec-chat-first.md` §14 and pending — see §3.1.**

## 5. Known issues and technical debt

| ID | Issue | Severity | Notes |
|---|---|---|---|
| KI-01 | ~~Flaky integration tests on main~~ **RESOLVED (2026-12-23):** (a) `SequentialRunTests` now waits for the deliverable to exist before asserting the SSE sequence — deterministic ordering (`test(t-16-fix)` commit, D-14 executed); (b) root cause of the `promptTokens = 0` race: `RagLabApp.ResetAsync` never reset `StepExecutor.Inner`, so a token-less executor from an earlier test class leaked into later classes — fixed by resetting to `NoOpStepExecutor` in `ResetAsync`. Verified with repeated full-suite runs (3+ consecutive clean) | Resolved | — |
| KI-02 | ~~**No CI**~~ **CI exists (T-33, GitHub Actions — Q-08 confirmed):** `.github/workflows/ci.yml` runs on every push/PR to main — solution build + unit tests + Testcontainers integration tests + frontend build + the offline golden-set eval gate; it never calls a real LLM (constitution §3). `.github/workflows/nightly.yml` runs off-peak (20:07 UTC) + manual dispatch — `evals-offline` (deterministic structural gate, no secret) and `evals-live` (golden `--live` eval against real Gemini behind a `GEMINI_API_KEY` repo-secret guard; eval reports uploaded as artifacts). Red-team `--redteam --live` and scenarios `--scenarios` wiring is stubbed with TODOs pending T-31/T-32; red-team zero-compliance is a hard gate once wired. **Remains (user action):** branch-protection rules (required checks, required status) cannot be configured by agents — enable them on `safyan-dev/docai` to enforce the CI lane; also add the `GEMINI_API_KEY` repo secret for the nightly live lane | High for multi-agent work | T-33 |
| KI-03 | Planner quality unmeasured — the product's riskiest assumption (A-02) has never been tested with real tasks | High | The golden-set harness (T-30) measures retrieval/answer quality; a dedicated planner-quality spike (% plans executable unedited) is still outstanding — D-13 PROPOSED |
| KI-04 | ~~Injection defenses structural only~~ **Harness in place (T-31):** 8 poisoned + 2 benign fixtures, behavioral checks unit-tested, `--redteam` binary zero-compliance gate wired into nightly. **The first LIVE run against real Gemini is still pending** — needs the `GEMINI_API_KEY` repo secret (or a local run: `dotnet run --project evals/DocAI.Evals -- --redteam --live`); A-04 remains formally unvalidated until that passes | High for trust claims → now gated | First live run |
| KI-05 | Tool-call history is not persisted at tool-call granularity (in-memory registry log + SSE events; no `tool_calls` table) — audit drill-down may not survive restarts | Medium | Architecture planned the table; never scheduled ❓ |
| KI-06 | `RealStepExecutor` agent prompts are first-cut (basic instruction + context assembly); retrieval for steps uses direct store calls rather than always going through the tool registry | Medium | Documented seam; quality unknown until live evals run |
| KI-07 | Security debt: CORS `AllowAnyOrigin`, no auth, no rate limits — acceptable only under the single-user local constraint (A-06) | Medium (scoped) | Deferred by decision |
| KI-08 | ~~Frontend placeholders~~ **RESOLVED:** Delegate/Review fully implemented (T-26/T-27/T-28/T-29). Remaining nuance: chat rehydration from the persisted server-side sessions into the UI after reload is still client-side in-memory — schedule a small test case if desired | Resolved (with a follow-up candidate) | — |
| KI-09 | `docs/` did not exist until this documentation phase — agents operated from conversation memory + the plan file | Process debt — RESOLVED | Agents now write back into these artifacts (verified: T-19/T-33 agents updated this file) |
| KI-10 | Migration snapshot contains `MigrationEmbeddingDimensions.cs` helper (dimension juggling from early test setup) — worth review when PDF/DOCX or schema changes resume | Low | Cosmetic |
| KI-11 | ~~DocAI rename asymmetry~~ **RESOLVED:** all branches carry `DocAI.*` namespaces; GitHub repository renamed to `safyan-dev/docai` (remote updated) | Resolved | Decision D-16 |

## 6. Contradictions with product requirements

| Where | Contradiction | Disposition |
|---|---|---|
| FR-01.4 "common document formats" vs implementation (`.txt`/`.md` only) | Requirement wording broader than the approved deferral | Amend requirement (recommended) or schedule PDF/DOCX |
| FR-01.2 collections — planned in architecture, never scheduled or built | Silent gap | Schedule (new test case) or amend FR-01 |
| FR-03.2 "determine whether task requires RAG, one agent, or multiple agents" vs Planner always producing a multi-step plan | No trivial-task router | Decide: accept flat-plan-only for MVP or schedule router |
| FR-07.5 costs — tokens tracked, USD cost estimate absent | ~~Requirement says "execution costs"~~ **RESOLVED by T-23:** `estimatedCostUsd` (estimate, config-driven price table) + `durationMs` on runs and executions | Resolved |

## 7. Resume criteria (per project-constitution §4)

**Met 2026-12-23.** (1) Artifacts approved (D-17). (2) Open questions resolved or carried in §8. (3) D-14/D-15 executed; D-13 remains PROPOSED. (4) Remediation executed: KI-01 fixed, KI-02/KI-04/KI-08/KI-11 resolved by catalog completion.

## 8. Open questions requiring human decisions

| ID | Question | Status |
|---|---|---|
| Q-01 | Merge the three in-flight branches (D-15) | **Resolved** — merged 2026-12-22 |
| Q-02 | Add `collections` to the MVP (new test case) or amend FR-01.2 out of MVP? | Open |
| Q-03 | What counts as a "sensitive operation" requiring human approval beyond plan approval (FR-06.6)? | Open |
| Q-04 | What should happen when a document is deleted while a run referencing it is in progress (currently: dependency on plan-time InputScope; behavior requires investigation)? | Open |
| Q-05 | FR-01.4: amend requirement to text-only MVP, or schedule PDF/DOCX now? | Open |
| Q-06 | FR-03.2: is a trivial-task router (direct RAG answer instead of a plan) in MVP scope? | Open |
| Q-07 | Persist `tool_calls` at tool-call granularity (KI-05) — schedule now or accept SSE-only audit for MVP? | Open |
| Q-08 | Approve CI provider: GitHub Actions assumed (T-33) — confirm. | **Resolved** — GitHub Actions implemented (T-33) |

## 9. MVP exit checklist (per product-brief §4/§6)

| Gate | State |
|---|---|
| Delegation demo: "Compare the refund policies in these two docs" → plan → approve → run with retry → deliverable with per-claim citations + labels | **Structurally proven** (T-32 offline 3/3, incl. contract-comparison with exactly 5 cited differences); **live Gemini run pending** (`--scenarios --live`) |
| Persisted replayable history | ✅ (runs/executions/events + SSE replay) |
| Cancel works | ✅ (T-19 boundary semantics) |
| Zero injection compliance on red-team set | **Gate built, first live run pending** (`--redteam --live` + `GEMINI_API_KEY` secret) |
| Golden-set baseline published | ✅ (offline); live baselines pending first nightly run |
| CI green per commit | ✅ implemented (T-33); **user action:** enable branch protection + add the `GEMINI_API_KEY` secret |

**Remaining before MVP declaration:** first live eval runs (needs `GEMINI_API_KEY` secret or local run), branch-protection rules (user action on GitHub), and the open FR questions (Q-02..Q-07) — plus the planner-quality spike (D-13) if its answer changes the Delegate UX.
