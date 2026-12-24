# Tools

Document RAG tool implementations and registry (search, read chunk, summarize).

**Owns:** `ITool` implementations and `ToolRegistry` for name lookup.

**Must not:** Own HTTP or fixed report stage flow (report path uses Search directly today).

**Entry points:** DI registration in `ServiceCollectionExtensions`; unit-tested contracts for future agent loops.