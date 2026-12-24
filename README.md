# DocAI

Upload documents, ask questions or request a report — get **cited** answers through a small, fixed agent pipeline behind a simple chat UI.

**Docs:** [`docs/intent.md`](docs/intent.md) · [`spec/SPEC-docai-v1.md`](spec/SPEC-docai-v1.md) · [`spec/capability-map.md`](spec/capability-map.md) · [`docs/architecture.md`](docs/architecture.md) · [index](docs/README.md)

## What it does

- **Upload** — Up to five documents per chat; parallel processing per file until each is ready.
- **Quick ask** — Factual questions → retrieval → streamed answer with citations (no verifier chain).
- **Report / analyze** — Compare or synthesize → document workers → verifier → writer → markdown with citations.
- **Sessions** — Reopen earlier chats; progress and evidence stay visible.

## How it works

- **Backend:** ASP.NET Core (.NET 10), custom orchestrator, PostgreSQL + `pgvector`.
- **LLM:** Gemini via OpenAI-compatible API (embeddings + chat).
- **Frontend:** React + Vite, chat-first workspace (shadcn-style).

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

Quality bar: [CONSTRAINTS.md](CONSTRAINTS.md). Agents: [AGENTS.md](AGENTS.md).

```bash
./scripts/check-fast.sh          # build + unit tests + secrets (~90s)
./scripts/check-task.sh          # check-fast + coverage ratchet
./scripts/check-security.sh      # dependency scan (CI; needs osv-scanner)

dotnet build DocAI.slnx
dotnet test tests/DocAI.UnitTests/DocAI.UnitTests.csproj
dotnet test tests/DocAI.IntegrationTests/DocAI.IntegrationTests.csproj
cd frontend && npm ci && npm run build
dotnet run --project evals/DocAI.Evals -- --offline
```

Sample document: [`sample-faq.md`](sample-faq.md).