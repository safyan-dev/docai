# Memory (sessions)

Session identity, message history, compaction, and persisted report deliverables attached to threads.

**Owns:** `IChatSessionRepository`, conversation session store/compactor, `ISessionDeliverableStore`.

**Must not:** Vector search, ingest workers, or route definitions.

**Entry points:** Session list/create/detail APIs; deliverable GET endpoints; Rag pipeline reads/writes turns via `ISessionStore`.