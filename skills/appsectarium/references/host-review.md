# Run and resume from the invoking session

Use the [review workflow](../../../docs/review-effort.md) for selection, ordering,
verification, and stop rules. The commands here connect its queue to native
plans, claims, and receipts.

## Prepare and authorize

Use `project prepare` for a repository. For a PR, use
`investigate review-inventory` with a stable `--repository-key`, pinned `--changed-from` and `--target`,
the applicable `--merge-base`, and a [diff mode](../../../docs/scanning.md#pick-the-scan-scope).
Bind the resulting inventory with `project bind`. Inspect `impact_scope` and
pin the IDs whose relationships are affected by the change. A broader scan
can provide context for this decision. Keep all changed paths in the plan's
`change_pass`, including deletions and zero-candidate paths. Compare base and
current evidence as available.

For a retained delta, compare equivalent inventories using the same
repository key, stream, deployment, and memory store. Save the comparison and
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
  --scope-review-ids "$RUN/scope.json" --selection policy > "$RUN/plan.json"
```

Save the edited draft and register it.

```sh
appsectarium state plan --project-run "$PROJECT" --claim "$CLAIM" \
  --input "$RUN/plan.json" --operation-key "$PLAN_KEY"
```

Generation 0 starts a new stream. Keep the claim private. On resume, read
`state status` and obtain fresh work under the original claim. Replace a plan
with `--expected-plan-id` using the current plan ID. The scoped IDs stay
fixed even when selected and deferred work changes.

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
the current parent plan ID. Get a fresh work package. Keep any named required
checks in the queue, and use a structured
[threat model checkpoint](../../../docs/review-memory.md#checkpoint-a-full-review)
when the broader checks need to be retained as a model.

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

## Close the review

For an early report, summarize the queue and native status using the recorded
batch results. Keep the claim open for remaining work. At a stopping point,
close the latest admitted project with `state end --status auto` and its
matching claim and operation key. Render `report --close-receipt` for that
frozen admission. A native report binds the admitted batch. Use the native
status, earlier batch admissions, and queue to report across the entire
review. Save the close receipt, memory, and the queue's stop reason and
resume check together.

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
