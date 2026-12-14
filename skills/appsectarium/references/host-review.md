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
--operation-key "$CLAIM_KEY"`. When Full is requested on a closed priority
plan, add `--policy full`. Carry forward applicable decisions by re-admitting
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
the first plan. Start with a priority template. Before submitting it, edit
`selected_review_ids` to contain the exact IDs eligible for the first work
under the [preset rules](../../../docs/review-effort.md#decide-which-ids-enter-the-plan).
Keep every other in-scope ID in `deferred_review_ids` with a reason. The
template's selection supplies ranking hints. The queue supplies the deciding
check and evidence location for each chosen ID.

```sh
appsectarium state status --project-run "$PROJECT"
appsectarium state claim --project-run "$PROJECT" --expected-generation "$GENERATION" \
  --attempt-id "$ATTEMPT" --operation-key "$CLAIM_KEY" > "$CLAIM"
appsectarium state plan-template --project-run "$PROJECT" \
  --scope-review-ids "$RUN/scope.json" --policy value --selection policy > "$RUN/plan.json"
```

Seed the queue with the pinned inventory, applicable saved checks, and the
source orientation needed for the first batch. Save the active IDs or named
checks and their first deciding fact. Register the edited priority plan and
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

## Add work to the current plan

For Fast or Standard, keep the current plan policy. Record the promotion
basis in the queue and move only those exact IDs from `deferred_review_ids`
to `selected_review_ids` in the current draft. Keep earlier selections, the
original scope and recorded change-pass entries. Register the update with
the current parent plan ID, then request fresh work for the exact batch.
Keep all other deferred IDs and their reasons in the same queue. The plan
can close with those IDs deferred when the preset's work is done.

For a Full review, finish the priority work, then generate the broader draft
with `state plan-template --policy full` against the same project and
original scope. Carry forward the change pass and register the draft with
the current parent plan ID. Rerank the queue for the broader stage. When
the walkthrough identifies modeled checks, save the scoped flow plan as a
[threat model checkpoint](../../../docs/review-memory.md#checkpoint-a-full-review).
Then request fresh work for the exact batch so it includes the saved model
basis. If you read a work package to prepare the model, get a new one after
the checkpoint. Refresh work again if that basis changes before admission.
Update the model across
batches and include dispositions for all modeled checks at the final
checkpoint. The model can carry checks with zero native IDs. If the project
uses temporary memory, retain the flow plan and check results in the queue
and the named cases in the closing admission.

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
finalized response. For a batch with no native IDs, pass explicit `--review-ids ""`
and record named source checks or change-pass accounting. Use
`investigate source-review-check` to [validate source citations](../../../docs/review-cli.md#open-new-source-questions).
To include named checks in the native report, add them to the bundle manifest's
`source_review_cases`. Give each case an ID, owner path, actor, conditions, status,
next deciding facts, and checks with their own IDs, questions, statuses, and
cited lines. For pending questions
with new evidence, use [native pending and fact operations](../../../docs/review-cli.md#track-and-record-work)
when they apply. Use fresh work and exact [supersession parents](#supersede-a-decision)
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
batch results. Keep the claim open for remaining work. At a stopping point,
close the latest admitted project with `state end --status auto` and its
matching claim and operation key. Render `report --close-receipt` for that
frozen admission. A native report binds the admitted batch. Use the native
status, earlier batch admissions, and queue to report across the entire
review. Include the final state of the named checks in the closing admission
or modeled checkpoint so the receipt can reproduce them. Save the close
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
