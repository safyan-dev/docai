# DocAI Project Constitution

**Status:** CONFIRMED — approved for execution 2026-12-22 (user direction: "continue with plan … all agents should follow the docs")
**Date:** 2026-12-22
**Authority:** This document governs all BMAD agents working on DocAI. Where any agent's plan, prompt, or conversation history conflicts with an approved artifact in `docs/`, the artifact wins.

## 1. Identity of the product

DocAI is being evolved from a RAG question-answering prototype into an **Agentic Document Workspace**. The three primary user interactions are:

1. **Ask** — upload documents, ask questions, get cited answers (existing RAG pipeline).
2. **Delegate** — describe a task in natural language, review an auto-generated plan, approve it, watch specialized agents execute it.
3. **Review** — inspect execution history, verify findings against sources, receive and export deliverables.

**Core principle: users delegate tasks, not agents.** Users never create or configure agents; they describe outcomes and approve plans.

## 2. Source of truth hierarchy

| Rank | Artifact | Governs |
|---|---|---|
| 1 | `docs/project-constitution.md` | Agent conduct, process rules |
| 2 | `docs/business-requirements.md` | Why the product exists, target users, success criteria |
| 3 | `docs/product-brief.md` | What the product is, MVP boundary, what it will not do |
| 4 | `docs/functional-requirements.md` | FR-xx identifiers, acceptance criteria, traceability status |
| 5 | `docs/user-journeys.md` | Target UX flows, screens, progressive disclosure |
| 6 | `docs/decision-log.md` | Every approved technical/product decision with rationale |
| 7 | `docs/implementation-status.md` | The living truth about what is built, broken, missing |

`docs/implementation-status.md` is updated by agents as they complete work; documents 1–6 change only through the review process below.

## 3. Agent operating rules

- **Read before acting.** Every agent must read the relevant approved artifacts before starting assigned work. No agent relies exclusively on conversation history or assumptions.
- **Write back.** Agents document outputs, decisions, and changes into the appropriate artifact (status updates into `implementation-status.md`; new decisions into `decision-log.md` as PROPOSED until approved).
- **No silent assumptions.** An assumption must be recorded as an open question or a PROPOSED decision. Assumptions are never silently converted into approved requirements.
- **One unit of work = one branch = one PR.** Implementation proceeds test-case by test-case (T-xx identifiers from `docs/functional-requirements.md`): failing test first (red), minimal implementation (green), full suite green, single PR titled with the exact test-case title. Fixes to merged work land as `T-xx-fix` PRs; history is never amended.
- **Commit authorship:** commits carry the project owner's identity only — no assistant co-author trailers.
- **Preserve working functionality.** Refactors require a green suite before and after. Broken behavior is fixed via a new PR, never bypassed.
- **Evidence over agreement.** Agent agreement is never treated as proof of correctness. Findings must be verified against source documents; verified/unverified/conflicting labels come from deterministic checks, not consensus.
- **Never call real LLM APIs in CI tests.** Unit and integration tests use fakes (`tests/DocAI.Contracts`). LLM-dependent evaluation is a separate nightly lane (T-30–T-33).

## 4. Current phase

**RESUMED — implementation continuing under the approved artifacts (2026-12-22).** The foundational documents were approved for execution by the user's direction to continue. Remaining work follows the test-case catalog in `docs/functional-requirements.md` and the resume criteria in `implementation-status.md`: reconcile the in-flight branches (D-15), fix the flaky completion races (KI-01, D-14), then proceed through T-18..T-33. Remediation items take precedence over new features where they gate trust (KI-02/KI-03/KI-04).

## 5. Non-negotiables for the MVP (carried from the approved plan)

- Every claim in a deliverable carries a source citation; Verified/Unverified/Conflicting labeling is mandatory and conservative.
- Plans require explicit user approval before execution; approved plans are immutable.
- All agent tools are read-only over the user's documents in the MVP.
- Guardrails: data-fencing of document text, injection flagging at ingest, citation verification.
- Prompt-injection behavioral compliance on the red-team set must be zero before MVP exit.

## 6. Document status conventions

- **CONFIRMED** — reviewed and approved by the human owner.
- **PROPOSED** — written by an agent, awaiting review. Must not be treated as binding.
- **OPEN QUESTION** — unresolved; blocks nothing but must be tracked.

Until this document is marked CONFIRMED, all seven foundational artifacts are DRAFT.
