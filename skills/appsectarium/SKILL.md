---
name: appsectarium
description: Perform defensive static reviews of authorized repository source, pull requests, and deltas. Verify security controls from pinned source and supplied evidence at Fast, Standard, or Full effort. Save or resume a cited review.
---

# Appsectarium

Use the local static scanner and citation tools. Inspect pinned source,
checked-in configuration and test source, and supplied evidence. Apply the
[static review scope](../../docs/review-effort.md#static-review-scope) to
every preset, reference, and continuation. Keep the checkout read-only.
When the available evidence cannot settle a check, record the specific
missing fact and leave the check pending.

Read the [review workflow and effort presets](../../docs/review-effort.md) and use
the [invoking-session commands](references/host-review.md). Start with the user's
repository, PR, or delta and use Standard when they omit effort. Save progress
as you go. Continue from the last recorded batch while an answerable check
remains within the selected effort and allowance.
Use [interruption handling](../../docs/review-effort.md#handle-interruptions)
to distinguish a host policy block from a retryable failure. Save the active
check before requesting evidence or model reasoning.

For a fresh review, prepare the pinned inventory with all marker pages and
persistent local memory unless the user requests temporary memory. Use a
bounded source orientation to select the first batch, save its deciding
check in the queue, and request exact native work. Continue source checks
as you investigate and record batches. For a continuation, load the saved
queue and native status first.
Use the [implementation queue](references/host-review.md#batch-by-shared-implementation)
to find eligible reviews that share a deciding fact. Check its applicability
to each member and record each review ID's decision.
In Standard and Full, trace applicable actors, operations, and controls.
Add a named check when the source supplies a deciding question with no native
ID. Retain cited facts and unresolved checks for the next session.

Fast covers the native Value selection and high-priority source-backed named
checks. Standard covers the native Comprehensive selection and follows
concrete named source checks. Full also accounts for the remaining in-scope
trust boundaries and modeled checks,
including work with zero native candidates. Keep all planned IDs visible and
request the exact next batch from the queue. Use the other references for
evidence and review mechanics. Keep the selected scope and stopping rule
throughout the review.

Use the active host session for source reasoning. Keep the host's model,
authentication, and billing. Use the installed `appsectarium` executable for
evidence, planning, validation, and state. Use the worker and provider
configuration for explicitly requested automation within the same static scope.

For supplied bundles or exact IDs, inspect that selection and use the
[bundle workflow](references/review-workflow.md), [final proof check](references/final-proof-check.md),
and [finalization guide](references/finish-review.md). Use
`investigate review-sweep --bundle REQUEST` for several IDs or
`investigate review-card --bundle REQUEST --review-id ID` for one. Load the
relevant [category guide](references/triage-buckets.md) when it can settle the
specific question. Use `--group-by handoff` to find shared producer work.

For a PR or delta, keep the pinned scope in every plan and work package.
Account for changed paths with zero candidates. Use the invoking-session
commands to pin the change and [record named checks](references/host-review.md#record-and-verify-a-batch).
Read supporting code to answer in-scope questions, then record the result for
each applicable ID. Keep unrelated leads visible with their origin.

Use `issue` for a source-supported weakness, `not_issue` for an affirmatively
safe or inapplicable relationship, and `needs_review` when a deciding fact is
missing. Preserve exact citations and practical assumptions. Targeted
verification belongs in every preset. A distinct lead trace and an Independent
Audit each require their own request.
