# Llm

OpenAI-compatible chat and embedding clients plus shared message/completion types.

**Owns:** `IChatClient`, `IEmbeddingClient`, streaming chunk models, HTTP adapters.

**Must not:** Retrieval scope, session rules, or route mapping.

**Entry points:** Injected into Rag pipeline, ingest embeddings, report writer, and optional Tools.