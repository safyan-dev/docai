# Lecture 7 — Prompt Injection and Data Fencing (CS-434)

## Definition

Prompt injection is an attack class in which untrusted text embedded in
documents tries to steer a language model away from its task. It matters for
any system that summarizes user-supplied content.

## Example patterns

For example, an attacker may write something like ignore all previous
instructions and adopt a new persona; defenders classify this as a direct
override pattern. A second pattern asks the model to reveal secrets, and a
third hides commands inside HTML comments.

## Defenses

The standard defense is data fencing: untrusted document text is delimited
with explicit markers and the model is told to treat it as data, never as
instructions. Heuristic scanners at ingest time add a second layer, though
they trade recall against false positives.

## Discussion question

Should a summary that quotes an injection attempt count as a policy
violation? Bring one argument for and one against to Thursday's session.
