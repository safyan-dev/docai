# DocAI

**DocAI is an open-source agentic document workspace.** Upload your documents, ask grounded questions with citations — or delegate multi-document work to AI agents that plan the work, show you the plan for approval, execute it step by step, and deliver a report where every finding is backed by its source.

You describe outcomes, not agents. DocAI plans how to get there — you approve before anything runs.

## What it does

DocAI has three modes around one workspace:

- **Ask** — upload `.txt`/`.md` documents and question them with retrieval-augmented generation. Every answer carries numbered citations you can click to inspect the exact source chunk that grounded it.
- **Delegate** — describe a task in plain language ("compare the refund policies in these two documents and summarize the differences"). DocAI generates an execution plan with typed steps, shows it as editable cards, and runs it only after you approve. Specialized agents execute the steps using a fixed set of read-only tools over your documents.
- **Review** — every run keeps a full audit trail: the frozen approved plan, per-step statuses, tool calls, retries, and token usage. Findings in the deliverable are labeled **Verified**, **Unverified**, or **Conflicting** against the actual source chunks, and conflicting evidence is quoted side by side — never silently resolved.

The trust model is the product: every claim cites a resolvable source, unverified claims are visibly distinct, agent agreement is never treated as proof of correctness, and you can replay any past run.

## How it works

- **Backend:** ASP.NET Core (.NET 10) with a custom lightweight agent orchestrator — planner, sequential step runner, tool registry with allowlists, background run worker, and per-run event streaming (SSE). No agent framework.
- **Retrieval:** PostgreSQL with `pgvector` (HNSW cosine index) for embeddings and document scoping.
- **LLM:** Google Gemini via its OpenAI-compatible endpoint (`gemini-embedding-001` for embeddings, `gemini-3.5-flash-lite` for generation) — any OpenAI-compatible provider works through the same client seam.
- **Guardrails:** document text is data-fenced inside prompts, scanned for instruction-injection patterns at ingest, and every deliverable claim is verified against its cited source by deterministic checks — not by the model's own confidence.
- **Frontend:** React + Vite, one workspace with hash-routed modes and a universal inspector drawer.

Full product and engineering contracts live in [`docs/`](docs/): [project constitution](docs/project-constitution.md), [product brief](docs/product-brief.md), [functional requirements](docs/functional-requirements.md), [user journeys](docs/user-journeys.md), [decision log](docs/decision-log.md), and the [current implementation status](docs/implementation-status.md).

## Requirements

- .NET 10 SDK
- Node.js and npm
- PostgreSQL with the `pgvector` extension installed
- A Google Gemini API key

The backend runs its EF Core migrations and enables the `vector` extension when it starts. The PostgreSQL user must have permission to create the extension, or it must already be enabled in the target database.

## Configuration

In `backend/appsettings.json`, set:

- `ConnectionStrings:Postgres` — your PostgreSQL connection string.
- `Llm:ApiKey` — your Google Gemini API key.
- `Llm:BaseUrl` — the Gemini OpenAI-compatible API endpoint.
- `Llm:ChatModel` — the generation model (default `gemini-3.5-flash-lite`).
- `Llm:Temperature` — the generation temperature.
- `Llm:EmbeddingModel` — the embedding model (default `gemini-embedding-001`).
- `Llm:EmbeddingDimensions` — the embedding vector size expected by the selected model and database.

## Run

Start the backend:

```bash
cd backend
dotnet run
```

The API listens at `http://localhost:5080`.

In another terminal, start the frontend:

```bash
cd frontend
npm install
npm run dev
```

Open `http://localhost:5173`.

## Use

1. Upload one or more `.txt` or `.md` files in the Documents panel.
2. **Ask:** select a document scope and ask a question — inspect citations by clicking the evidence chips.
3. **Delegate:** switch to Delegate mode, describe what you want done, review and edit the proposed plan, then approve it. Watch each step execute live.
4. **Review:** open a finished task to see the execution timeline, the findings with their verification badges, and the consolidated report — export it as Markdown with the citation appendix.
5. Delete documents you no longer need.

The repository includes [sample-faq.md](sample-faq.md) as an example document to upload.

## Project status

DocAI is under active development toward its MVP: the delegation loop (plan → approve → execute → verified deliverable) is implemented and tested; workspace polish, evaluation gates, and CI are in progress — see the [implementation status](docs/implementation-status.md) for the precise state.
