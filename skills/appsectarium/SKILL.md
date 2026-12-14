---
name: appsectarium
description: Review a repository, pull request, or delta with Appsectarium. Pick Fast, Standard, or Full effort, verify source evidence, and save or resume the review.
---

# Appsectarium

Read the [review workflow and effort presets](../../docs/review-effort.md) and use
the [invoking-session commands](references/host-review.md). Start with the user's
repository, PR, or delta and use Standard when they omit effort. Save progress
as you go. Continue from the last recorded batch while an answerable check
remains within the selected effort and allowance.

For a fresh review, build the queue from the inventory and a bounded source
walkthrough. For a continuation, load the saved queue and native status first.
In Standard and Full, trace applicable actors, operations, and controls.
Add a named check when the source supplies a deciding question with no native
ID. Retain cited facts and unresolved checks for the next session.

Use that workflow to decide what enters the plan. Fast and Standard select
exact IDs from the queue. Standard adds an ID or shared group when it can
cite what makes the risk plausible and name the fact that would decide it.
Full is the preset that schedules the remaining admitted work across the
pinned scope. Use the other references for evidence and review mechanics.
Keep this workflow's preset, queue, and stopping rules throughout the review.

Use the active host session for source reasoning. Keep the host's model,
authentication, and billing. Use the installed `appsectarium` executable for
evidence, planning, validation, and state. Use the worker and provider
configuration for explicitly requested worker automation. Keep review actions
to source inspection and analysis of supplied evidence.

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
