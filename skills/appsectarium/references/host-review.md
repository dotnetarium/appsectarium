# Run and resume from the invoking session

Use the [review workflow](../../../docs/review-effort.md) for selection, ordering,
verification, and stop rules. The commands here connect its queue to native
plans, claims, and receipts. Use the [static review scope](../../../docs/review-effort.md#static-review-scope)
for all work, including exact-ID bundles, model checks, and audit.

## Open the review or resume it

Use the saved queue, project receipt, and claim when continuing an open
review. Read `state status --project-run "$PROJECT"`, reconcile it with the
queue, and get fresh `state work` under the same claim for the next exact
batch. Apply [interruption handling](../../../docs/review-effort.md#handle-interruptions)
before retrying a write. Keep the claim private.

Update the saved queue in place across batches and effort changes. Point it
to the current plan, generation, and latest receipt. Save each stage's
report and receipt separately, and archive a copy of the earlier queue with
that stage when needed.

For a saved close, use the latest applicable receipt. Continue unfinished
work with `state claim --close-receipt "$CLOSE" --attempt-id "$ATTEMPT"
--operation-key "$CLAIM_KEY"`. When Standard or Full follows a closed Value
plan, add `--policy comprehensive`. Carry forward applicable decisions by re-admitting
their exact responses or revalidating them for the new work package. For new
evidence on admitted decisions, use [targeted verification](#verify-after-close).
Use the original scope and queue for each of these operations.

Read the saved facts and check outcomes from the queue and fresh work. For
source-only work with no native IDs, use `memory knowledge-list` on the
same inventory and store, and `memory model-work` when a model is present.
Reopen a saved question when the fact that decided it changes.

## Prepare a new review

For a repository, prepare one inventory and project before the first claim.
Use `project prepare` with `--all-marker-pages true --memory-mode persistent`.
For a PR, use `investigate review-inventory` with `--all-marker-pages true`,
a stable `--repository-key`, pinned `--changed-from` and `--target`, the
applicable `--merge-base`, and a [diff mode](../../../docs/scanning.md#pick-the-scan-scope).
Bind the resulting inventory with `project bind --memory-mode persistent`.
Use temporary memory only when the user requests it. Check the preparation
result and report any persistent memory error. Inspect `impact_scope` and
pin the IDs whose relationships are affected by the change. A broader scan
can provide context for this decision. Keep all changed paths in the plan's
`change_pass`, including deletions and zero-candidate paths. Compare base and
current evidence as available.

For a retained delta, compare equivalent inventories using the same
repository key, stream, deployment, memory store, and marker admission mode.
Use the baseline inventory's `marker_admission.all_pages` to choose the mode.
Save the comparison and
its affected IDs. Keep the changed paths as required queue checks. Supplement
the captured source paths with the pinned Git comparison or supplied change
manifest when available.

```sh
appsectarium memory review-delta --close-receipt "$BASE_CLOSE" > "$RUN/baseline.json"
appsectarium memory review-delta --project-run "$PROJECT" \
  --baseline "$RUN/baseline.json" > "$RUN/delta.json"
jq '.affected_review_ids' "$RUN/delta.json" > "$RUN/scope.json"
```

Use `--scope-review-ids "$RUN/scope.json"` when building the initial and
broader native plans for a PR or delta. The file is a JSON array and can be
empty. For a repository-wide run, omit the option. Keep the same scope after
the first plan. Set `POLICY=value` for Fast and use `--policy value --selection policy`.
Set `POLICY=comprehensive` for Standard or the initial Full plan and use
`--policy comprehensive --selection policy`. Keep the template's selected
IDs in the native plan. Fast uses Value priority and focused source checks.
For Standard and Full, read source for a concrete protected effect before
ranking the first batch, then use Value priority for the native queue. The
queue supplies the deciding check and evidence location for each ID. See the
[preset rules](../../../docs/review-effort.md#decide-which-ids-enter-the-plan).

```sh
appsectarium state status --project-run "$PROJECT"
appsectarium state claim --project-run "$PROJECT" --expected-generation "$GENERATION" \
  --attempt-id "$ATTEMPT" --operation-key "$CLAIM_KEY" > "$CLAIM"
appsectarium state plan-template --project-run "$PROJECT" \
  --scope-review-ids "$RUN/scope.json" --policy "$POLICY" --selection policy > "$RUN/plan.json"
```

Seed the queue with the pinned inventory, applicable saved checks, and the
source orientation needed for the first batch. Save the active IDs or named
checks and their first deciding fact. Register the scoped plan and
request exact work for that batch. Set `IDS` to the comma-separated active
review IDs, or to an empty string for named checks without native IDs.
Standard continues its source walkthrough while taking answerable batches
from this same queue.

```sh
appsectarium state plan --project-run "$PROJECT" --claim "$CLAIM" \
  --input "$RUN/plan.json" --operation-key "$PLAN_KEY"
appsectarium state work --project-run "$PROJECT" --claim "$CLAIM" \
  --review-ids "$IDS" > "$RUN/first-work.json"
```

Generation 0 starts a new stream. Replace a plan with `--expected-plan-id`
using the current plan ID. The scoped IDs stay fixed across selection updates.

## Plan checks from the source

Use `investigate outline`, `source`, `symbol`, and `references` to walk the
entry points, effects, and controls in the pinned scope. Save the expected
control and deciding question before inspecting the relevant source, existing
test assertions, or supplied evidence. Use `investigate source-review-plan` for bounded source
assignments and `investigate source-review-check` to validate quoted evidence
for a named question. For a PR or delta, keep named questions anchored to a
changed path or affected relationship. Supporting files can supply evidence
for that question. Keep the named check and any related native IDs in the
same queue.

## Batch by shared implementation

List implementation groups from the pinned inventory using the current native
selection (`value`, `comprehensive`, or `full`). Page with `next_offset` if
needed.

```sh
appsectarium investigate review-inventory-list --inventory "$INVENTORY" \
  --selection "$POLICY" --group-by implementation
```

Start with the next ranked ready ID. Consider other ready IDs in its group
that are eligible under the current plan and scope. Batch the ones that share
the deciding question, within the review allowance. Use the group's checks
and member evidence to choose those IDs, then request their exact work as
usual. Continue through the queue for remaining IDs and named checks.

Use `investigate review-card` for an individual check. Use
`investigate review-sweep` when several IDs share a deciding question. Its cards
refer to shared source excerpts using `helper_context_ids`. Save the verified
fact, its citations, and the applicable IDs in the queue so it can be reused
across requests and on continuation. Check each member's caller, branch,
operand, and effect before using that fact. Give each member its own verdict
or pending question, and split the batch when a member needs different evidence.

## Add work to the current plan

For Fast, keep earlier selections when new source evidence justifies adding
a deferred ID. Record the deciding fact in the queue, register the update
with the current parent plan ID, and request fresh work for the exact batch.
Keep the original scope and recorded change-pass entries. For Standard,
continue through the Comprehensive selection and record the answer for each
eligible ID. When resuming a Value-based Standard plan, register the scoped
Comprehensive template as an update using the same claim, current parent plan
ID and recorded change pass.

For a Full review, finish the priority work, then generate the broader draft
with `state plan-template --policy full` against the same project and
original scope. Carry forward the change pass. The persistent template requires
modeling by default. If the walkthrough establishes that modeling is inapplicable,
set `modeling.status` to `not_applicable` and give the source-backed reason in
`modeling.reason` before registering the draft. Register it with the current
parent plan ID and rerank the queue. When modeling is required, save the scoped
flow plan as a [threat model checkpoint](../../../docs/review-memory.md#checkpoint-a-full-review).
Then request fresh work for the exact batch and load its modeled checks with
`memory model-work --project-run "$PROJECT"`. Record the check IDs and basis IDs
in the queue. Refresh both when the basis changes before admission. Preserve
the plan's `modeling` field when updating the change pass or broader plan.
Update the model across batches and give all modeled checks dispositions at
the final checkpoint. Walk the remaining in-scope trust boundaries and add
named checks for protected effects with zero native IDs. For
temporary memory, retain the flow plan and check results in the queue and the
named cases in the closing admission.

## Record and verify a batch

```sh
appsectarium state work --project-run "$PROJECT" --claim "$CLAIM" \
  --review-ids "$IDS" > "$BATCH/work.json"
appsectarium investigate review-bundles "$ROOT" --inventory "$INVENTORY" \
  --review-ids "$IDS" --output "$BATCH/bundles"
appsectarium investigate review-bundle-finalize --bundle "$REQUEST" --draft "$DRAFT" \
  --source-root "$ROOT" --journal-dir "$BATCH/citations" --output "$RESPONSE"
appsectarium state record --project-run "$PROJECT" --claim "$CLAIM" \
  --work-package "$BATCH/work.json" --run "$BATCH/bundles" \
  --reviewer "$REVIEWER" --operation-key "$RECORD_KEY" > "$BATCH/admission.json"
appsectarium state status --project-run "$PROJECT" > "$BATCH/status.json"
```

Use exact batch IDs in both commands and the original request filename for the
finalized response. For a pending decision, record the specific missing evidence
in the draft's `blockers` field and in the queue. The finalizer carries it into
`investigation.blockers`. For a batch with no native IDs, pass explicit `--review-ids ""`
and record named source checks or change-pass accounting. Use
`investigate source-review-check` to [validate source citations](../../../docs/review-cli.md#open-new-source-questions).
To include named checks in the native report, add them to the bundle manifest's
`source_review_cases`. Give each case an ID, owner path, actor, conditions, status,
next deciding facts, and checks with their own IDs, questions, statuses, and
cited lines. For pending questions
with new evidence, use [native pending and fact operations](../../../docs/review-cli.md#track-and-record-work)
when they apply. When a group depends on library behavior, read the pinned
manifest, lockfile, and available source, existing tests, or supplied evidence
for that exact dependency version. Queue the deciding fact once and check its
applicability to each ID. Record the version and specific missing artifact if
the behavior remains unresolved. Use fresh work and exact [supersession parents](#supersede-a-decision)
for a changed decision. Save the updated queue after refreshing status.
If the host blocks a check and permits other work, keep the affected IDs in
the queue and request fresh `state work` for the next independent, permitted
IDs. Preserve the original scope and any prior admitted decisions.

## Retain what the review learned

Keep named checks with stable IDs in the queue, including their conditions,
citations, and outstanding prerequisites. Use a persistent project for
continued reviews. Record reusable observations with `memory knowledge-put`
using the [attributed source-fact input](../../../docs/review-memory.md#record-a-source-fact-or-share-review-context).
Use the memory store from the project receipt. Check applicability before
using a retained fact. Update it with the current parent revision when its
evidence changes. For modeled checks, load current work with `memory model-work`
and bind an updated answer to its saved basis. A temporary review can retain
its queue and receipts beside the project for the next session.

## Close the review

For an early report, summarize the queue and native status using the recorded
batch results. Before ending a turn, check both `attempt_status` in `state status`
and the next eligible work in the queue. Native plan completion
covers the current selection. Continue in the same turn while the queue has
answerable work under the preset's remaining allowance. For Full, reconcile the
pinned IDs, changed paths and named checks with native status and the queue.
If the host ends the turn while `attempt_status` is `running`, report an open
checkpoint with the counts, active IDs, and first unfinished check. On an
authorized resume, reconcile the saved queue and claim against the latest
committed status before requesting new work. At the preset's stopping point,
record any pending verification with the exact IDs, missing evidence, and
first resume check. Close the latest admitted project with `state end --status auto` and its
matching claim and operation key. Render `report --close-receipt` for that
frozen admission. A native report binds the admitted batch. Use the native
status, earlier batch admissions, and queue to report across the entire
review. Include the final state of the named checks in the closing admission
or modeled checkpoint so they appear in receipt replay. Save the close
receipt, memory, and the queue's stop reason and resume check together.

## Verify after close

When new evidence arrives, claim the latest applicable close with
`state claim --close-receipt FILE --verify-review-ids ID,ID --attempt-id ID --operation-key KEY`.
The verification claim inherits the pinned scope and takes only the nominated
current decisions from the closed generation. Use fresh work and close the
verification under its new claim. Preserve the earlier receipt and status.
If the closed review stopped before an ID received a decision, use a receipt
continuation with the same pinned plan to resume its unfinished work. Carry
forward valid earlier decisions by re-admitting their exact responses or
revalidating them for the current request.

### Supersede a decision

Use `report --run "$BATCH/bundles" --source-root "$ROOT" --reviewer "$REVIEWER"`
to obtain the incoming decision ID. Pass `--supersessions FILE` to
`state record` with entries shaped as
`{"decision_id":"NEW_ID","parents":["CURRENT_HEAD"],"reason":"Deciding evidence"}`.
Supply every current head for that subject from `payload.expected_parents`.
If a parent changes, refresh work before admission.

## Audit

Use the [independent reassessment procedure](second-pass-review.md) for an
explicit Independent Audit. Use a blind context for independent assessment
when the host supports it. If the reviewer already knows the baseline, label
the result as a same-session recheck. For a distinct lead trace, use the saved
origin and [source review procedure](source-review.md) under the requested
scope.
