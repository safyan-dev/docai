# DocAI — statement of intent

**Status:** Confirmed (2026-12-24). Canonical copy also lives in the Project store (`docs/intent/docai.md`).

## One line

Upload documents, ask or request a report, get cited results from a small fixed agent pipeline.

## Outcome

A small DocAI side project on GitHub that can be pitched in one line and demoed in five minutes, with a real orchestration story under a simple chat UI.

## Workflow

- **Ingest** — Up to **5** non-video documents per chat; parallel processing (one worker per document until all are ready); documents belong to the chat; reopen earlier chats.
- **Quick ask** — Factual/narrow questions → search/retrieval → cited answer (no verifier chain).
- **Report / analyze** — Compare or synthesize across the chat’s documents → document workers → **verifier** → **writer** with citations. Fixed pipeline — no LLM-generated plans or approve gates.

## UX bar

First screen and README make **upload → ready → ask** obvious. Progress and citations visible; simple shadcn-like chat home — no plan cards or delegate-mode chrome.

## Success

Explain in an interview: ingest parallelism, two request paths, why dynamic planning was skipped. Demo: upload several docs, cross-doc question, then a short report.

## Out of scope

Developer/public API, webhooks, batch jobs; plan-and-approve agent mode; production multi-user auth/SLAs/compliance; Reducto-scale parsing; video (audio unless added later).