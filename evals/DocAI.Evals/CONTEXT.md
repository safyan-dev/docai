# DocAI.Evals

Offline and live harnesses: golden RAG runs, red-team injection, showcase scenarios through real HTTP.

**Owns:** `EvalRunner`, `ScenarioRunner`, baselines under `evals/scenarios*`, fixture docs.

**Must not:** Ship product APIs; exercises V1 paths only (`/api/docs`, session ingest, `/api/chat`, session report).

**Entry points:** `dotnet run --project evals/DocAI.Evals -- --scenarios --offline` (CI gate).