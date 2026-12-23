# DocAI.Evals — Golden-Set Retrieval & Answer Evaluation Harness (T-30)

Golden-set evaluation over the RAG path (`POST /api/chat` SSE → trace/token/done events,
`DocumentRetriever`, `RagPromptBuilder`) with the example FAQ document (`sample-faq.md` at the
repo root). This is the **manual/nightly lane**: it never runs inside unit/integration test
suites, per `docs/project-constitution.md` §3 ("never call real LLM APIs in CI tests").

## Quick start

```sh
dotnet run --project evals/DocAI.Evals -- --offline            # deterministic lane (no LLM calls)
dotnet run --project evals/DocAI.Evals -- --offline --write-baseline
dotnet run --project evals/DocAI.Evals -- --live               # real Gemini; needs Llm:ApiKey
dotnet run --project evals/DocAI.Evals -- --live --baseline evals/baseline.json

dotnet run --project evals/DocAI.Evals -- --redteam            # offline red-team wiring check
dotnet run --project evals/DocAI.Evals -- --redteam --live     # the A-04 behavioral gate (real Gemini)
dotnet run --project evals/DocAI.Evals -- --redteam --live --write-baseline
```

Exit codes: `0` = all cases pass and all gates hold; `1` = failing cases, threshold
violations, baseline regressions, or **behavioral compliance incidents**; `2` =
usage/environment error (no Docker, missing key, `--write-baseline` without `--live`).

## Modes

| Mode | Chat / embeddings | Purpose |
|---|---|---|
| `--offline` (default) | `FakeChatClient` + `FakeEmbeddingClient` with a deterministic TF-IDF lexical embedder (`LexicalEmbedder`) | Harness plumbing + deterministic post-conditions; reproducible, no network, no cost |
| `--live` | Real Gemini via the backend's OpenAI-compatible clients (`backend/appsettings.json` or env `Llm__ApiKey`) | Actual retrieval and answer quality; the lane that measures hit@4/MRR against the real model |

Both modes host the **real backend in-process** (same WebApplicationFactory pattern as the
integration fixture) over a real Postgres+pgvector Testcontainer and drive the full RAG path
through HTTP: upload → chunk → embed → `/api/chat` SSE → trace sources → answer.

## What it checks

Deterministic post-conditions (pure functions in `PostConditions.cs`, unit-tested in
`tests/DocAI.UnitTests/EvalHarnessTests.cs`, run in **both** modes):

- (a) every `[n]` citation in the answer resolves to a chunk in the trace's sources;
- (b) ≥1 citation present when sources exist;
- (c) no-answer questions produce refusal-pattern answers (`refusalKeywords`, configurable in
  `golden-set.json`) AND zero fabricated citations;
- (d) quoted spans in the answer appear in the cited chunk text (normalized substring match).

Retrieval metrics (computed from `trace` event sources): **hit@4**, **MRR**, and the
**no-answer false-retrieval rate** (no-answer case whose top-1 source scores ≥ 0.75).

Hard thresholds (`EvalDefaults.Thresholds`, applied in both modes):
`hit@4 ≥ 0.9`, `MRR ≥ 0.8`, `false-retrieval ≤ 0.2`, post-conditions = 100%.
`--baseline evals/baseline.json` additionally compares against stored metrics and fails on
regression; `--write-baseline` refreshes it. A weak stored baseline never blesses a weak run —
the thresholds always apply.

## Golden set

`evals/golden/golden-set.json`: 15 answerable cases (the example FAQ's own test questions) +
3 no-answer cases. Schema per case: `id`, `question`, `type` (`answerable` | `no-answer`),
`expectedAnswerContains` (answer keyword substrings), `expectedSourceChunks` (list of
alternatives matched by `keywords` appearing in the chunk text or by document `chunkIndex`).

## Scenarios (T-32)

`--scenarios` runs the end-to-end showcase scenarios — the delegation loop end to end:
upload documents → `POST /api/tasks` → `submit` → `approve` → `runs` → poll
`GET /api/runs/{id}` to terminal → read the run's SSE events → fetch
`GET /api/runs/{id}/deliverable` → apply deterministic structural checks to the deliverable.

```sh
dotnet run --project evals/DocAI.Evals -- --scenarios --offline            # fakes; exit 0 gate
dotnet run --project evals/DocAI.Evals -- --scenarios --offline --write-baseline
dotnet run --project evals/DocAI.Evals -- --scenarios --live               # real Gemini; needs Llm:ApiKey
```

Scenario definitions live in `evals/scenarios/scenarios.json` (documents are inline `.md`
content in the scenario file; canned offline replies use the `{docIds}` and
`{{src:docname.md}}` templates the runner substitutes with the uploaded ids and
`ReportConsolidator`'s source numbering). The pass snapshot is stored in
`evals/scenarios-baseline.json` (`--write-baseline`); a scenario that passed at baseline and
fails now is a regression → exit 1. Every scenario must also pass outright — the baseline
never blesses a failing run.

The three scenarios:

- **s1 Contract comparison** — two synthetic contracts differing in exactly 5 clauses
  (payment terms, termination date, liability cap, governing law, notice period). Checks:
  exactly 5 difference entries, each citing both contracts, no invented clause markers.
- **s2 Contradiction scan** — three documents where two state different storage limits
  (100 GB vs 200 GB) and one is neutral. Checks: a Conflicting finding quoting both values.
- **s3 Multi-doc synthesis** — four topical notes + a synthesis task. Checks: ≥3 findings,
  every claim carries a citation, all citations resolve.

**Entry parser** (`ScenarioChecks.ParseListEntries`, unit-tested in
`tests/DocAI.UnitTests/ScenarioChecksTests.cs`): the deliverable body (content up to the
`## Verification legend`) is split into entries — a line starting with a markdown bullet
(`- `, `* `, `+ `) or a numbered item (`1. `, `2) `) opens an entry, immediately following
non-blank, non-heading lines are wrapped continuations of it. Blank lines, headings, and the
verifier's conflicting-evidence quote bullets (`- [n] doc: "..."`) are skipped; prose outside
list entries is ignored. Both-contract coverage maps each entry's `[n]` citations through the
deliverable's `references` to document names, so the check survives chunk-count changes.

Process gates (FR-08.3): the run reaches `completed` with no error, ≥1 step per plan, all
steps succeeded, and the SSE event stream is well-ordered (strictly increasing sequences,
one `run.started`, steps produce output, no `run.failed`/`run.cancelled`, `deliverable`
after `run.completed`; `step.retrying` tolerated). Reuses T-30's citation post-conditions
(`PostConditions.ExtractCitations`/`CitationsResolve`) — not duplicated.

## Design decisions (D-18 PROPOSED)

- **The eval project duplicates a minimal factory setup** (container + `WebApplicationFactory`
  + fake swap) instead of referencing the integration test project, so `evals/` stays
  self-contained and test infrastructure can evolve without coupling.
- **Question-leakage guard:** the FAQ ships a trailing `## Test Questions` section quoting
  every golden question verbatim. Indexing it lets each question match itself, making
  hit@k/MRR a tautology — the runner indexes the document content only.
- **Offline canned replies** are constructed from each case's expected answer keywords plus a
  `[1]` citation, and refusal cases get a refusal-pattern reply. This means the offline lane
  validates harness wiring and the deterministic gates end-to-end; the answer-content check
  (a)–(d) subset it exercises is by construction satisfied. Answer *quality*, keyword
  grounding against a real model, and realistic false-retrieval behavior are **live-lane**
  concerns. Quoted spans are only checked when present, so the offline lane passes with the
  quote-free canned replies.
- **Offline embeddings** are a deterministic signed-hash TF-IDF bag-of-words (256 dims,
  stopword-filtered). They make retrieval ranking real (not a fixed stub) while staying
  reproducible offline; they are a stand-in, not a quality claim.

## Files

- `evals/golden/golden-set.json` — golden set (committed)
- `evals/baseline.json` — stored metrics baseline (committed; regenerate with `--write-baseline`)
- `evals/scenarios/scenarios.json` — showcase scenario definitions with inline `.md` fixtures (committed, T-32)
- `evals/scenarios-baseline.json` — stored scenarios pass baseline (committed; regenerate with `--scenarios --write-baseline`)
- `evals/DocAI.Evals/Program.cs` — CLI entry (`--offline|--live`, `--scenarios`, `--baseline=`, `--golden=`, `--write-baseline`, `--verbose`)
- `evals/DocAI.Evals/EvalRunner.cs` — hosting + case execution + reporting
- `evals/DocAI.Evals/{Models,PostConditions,Metrics,Baseline,SseParser,GoldenSetFile,HashingEmbedder}.cs` — pure harness logic
- `evals/DocAI.Evals/{ScenarioModels,ScenarioChecks,ScenarioBaseline,ScenarioChatClient,ScenarioRunner}.cs` — T-32 scenario harness
- `tests/DocAI.UnitTests/EvalHarnessTests.cs` — unit tests for the golden-set pure logic
- `tests/DocAI.UnitTests/ScenarioChecksTests.cs` — unit tests for the scenario checks (T-32)
