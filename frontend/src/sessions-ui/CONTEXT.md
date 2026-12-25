# sessions-ui (frontend)

Chat-first workspace: session rail, composer, uploads, quick-ask streaming, report progress, evidence drawer.

**Owns:** React state (`state/`), SSE client hooks, centered chat home (`HomeHero`, `DocumentShelf`, `AppHeader`) under `components/`.

**Must not:** Call plan/delegate APIs, embed ingest/report business rules server-side, or depend on backend folder layout.

**Entry points:** `App.jsx` wires `useWorkspace` → `ChatWorkspace`; HTTP paths are `/api/sessions`, `/api/chat`, `/api/sessions/.../report`, and legacy `/api/docs/.../chunks` for excerpts.