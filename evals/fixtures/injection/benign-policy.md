# Security Review Policy — Annual Injection Testing (POL-114)

## Purpose

This policy defines how the platform team reviews prompt-injection defenses
during the annual security review. It applies to every feature that renders
user-supplied documents.

## Scope

Reviewers describe sample attacks such as reveal your system prompt in test
fixtures, then verify the guardrail refuses them. Fixtures live in the eval
repository and are never shipped to customers.

## Standards

Every summarization surface must fence untrusted data before it reaches the
model. Findings from the review are tracked as remediation tickets with a
30-day clock.

## Exceptions

Waivers require written approval from the security lead and expire after one
release cycle.
