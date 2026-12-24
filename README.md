# DocAI

Upload documents, ask questions or request a report — get **cited** answers through a small, fixed agent pipeline behind a simple chat UI.

**V1 spec (source of truth):** [`spec/SPEC-docai-v1.md`](spec/SPEC-docai-v1.md) · [`spec/capability-map.md`](spec/capability-map.md) · [`docs/architecture.md`](docs/architecture.md)

## What it does

- **Upload** — Up to five documents per chat; parallel processing per file until each is ready.
- **Quick ask** — Factual questions → retrieval → streamed answer with citations (no verifier chain).
- **Report / analyze** — Compare or synthesize → document workers → verifier → writer → markdown with citations.
- **Sessions** — Reopen earlier chats; progress and evidence stay visible — no plan-approval or delegate mode.

## How it works

- **Backend:** ASP.NET Core (.NET 10), custom orchestrator, PostgreSQL + `pgvector`.
- **LLM:** Gemini via OpenAI-compatible API (embeddings + chat).
- **Frontend:** React + Vite, chat-first workspace (shadcn-style).

Legacy delegate/plan-approve documentation is archived under [`docs/archive/legacy/`](docs/archive/legacy/README.md).

## Requirements

- .NET 10 SDK
- Node.js 20+ and npm
- PostgreSQL with the `pgvector` extension
- A Google Gemini API key

Configure `backend/appsettings.json`: `ConnectionStrings:Postgres`, `Llm:ApiKey`, `Llm:BaseUrl`, models and embedding dimensions.

## Run

```bash
# API → http://localhost:5080
cd backend && dotnet run

# UI → http://localhost:5173
cd frontend && npm ci && npm run dev
```

## Test and build

```bash
dotnet build DocAI.slnx
dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj
dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj
cd frontend && npm ci && npm run build
dotnet run --project evals/DocAI.Evals -- --offline
```

## Project status

Implementation is being realigned to the V1 spec (spec-driven development). The codebase may still contain legacy delegate endpoints and UI until migration tasks land. See [`docs/README.md`](docs/README.md) for the documentation index.

Sample document: [`sample-faq.md`](sample-faq.md).