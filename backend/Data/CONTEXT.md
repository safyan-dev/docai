# Data

EF Core persistence: PostgreSQL + pgvector schema, entities, migrations, startup initializer.

**Owns:** `RagDbContext`, entity types, `DatabaseInitializer`, design-time factory for `dotnet ef`.

**Must not:** HTTP, orchestration rules, or LLM calls.

**Entry points:** Consumed via `IDbContextFactory<RagDbContext>` from Memory, Search (`EfVectorStore`), and deliverable stores.