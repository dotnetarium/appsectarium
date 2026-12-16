# Review CLI reference

Use this guide to prepare, inspect, and record review work directly with the CLI. For an interactive review, load the skill from the archive and follow its invoking-session commands. [Review guide](review.md)

## Open an inventory or review bundle

Appsectarium can open inventories, ledgers, and review requests produced by v0.19.0. Use the project source and matching inventory when preparing new work.

`appsectarium state status --project-run FILE` reports an unclaimed stream at generation zero before the first claim. The status read leaves the state directory untouched.

```sh
appsectarium investigate review-inventory-list --inventory inventory-dir --ledger ledger.json --selection value
appsectarium investigate review-inventory-list --inventory inventory-dir --group-by implementation --limit 20
appsectarium investigate review-inventory-list --inventory inventory-dir --selection full --group-by handoff
appsectarium investigate review-jobs ./app --limit 20 --offset 0
appsectarium investigate review-tasks ./app --context-lines 4
appsectarium investigate review-bundles ./app --output ./review-run
appsectarium investigate review-bundles ./app --inventory ./inventory --review-ids "$review_id" --output ./chunk
```

Jobs list a page of reviews. Tasks show individual evidence questions. Bundles write a manifest, request files, a source binding, and a response directory. Limit request size with `--max-reviews` and `--max-bytes`. Use `--max-total-reviews` on a full run to reserve capacity across families and record deferred IDs. Selected runs inherit their inventory's repository identity, source scope, and material policy, and check the fingerprint before writing. Pass `--ledger` with a selection to check for finalized decisions. Use `--timings true` for phase details. On a fresh `review-inventory` run, standard error reports scan normalization, entry construction, cache normalization, fingerprinting and writing under `scan.inventory_microseconds`. These phases follow the source scan. The optional `scan.csharp_handoff_stops` section explains where binding stopped.

Filter the inventory by capability, CWE, path prefix, operand kind, or contract. Group by contract to find shared evidence questions or by implementation to plan source reads. A ledger must match both inventory fingerprints and the entry count. Value omits completed entries and reopens deferred questions when relevant dependencies or observations change.

Use `--group-by handoff` to read [converging C# paths](https://github.com/dotnetarium/appsectarium/blob/main/docs/cross-file-coverage.md#grouping-converging-calls) together. This optional view reads the matching `scan-cache.json`. Filters, ledger decisions and the selected queue apply before grouping. Page by group with `next_offset`. Use `matching_review_count` to count the individual reviews. A representative helps locate shared code. Check and record each member independently.

```sh
appsectarium investigate review-bundle-list --bundle request.json
appsectarium investigate review-card --bundle request.json --review-id "$review_id"
appsectarium investigate review-sweep --bundle request.json
appsectarium investigate review-response-schema --bundle request.json --output response.schema.json
appsectarium investigate review-bundle-diff --before previous-run --after current-run
```

Use a card to see the selected anchor, packed source, and suggested lookups. A sweep orders cards by source and shares repeated questions and excerpts. If excerpts disagree for the same range, inspect the individual cards. Each keeps its own ID and anchor.

Java authorization cards include captured Spring configuration and guard excerpts when they match the selected review's operand facts. A sweep stores repeated excerpts in `source_contexts` and links each applicable review through `helper_context_ids`. Use the card's operand locations to look up any evidence that the bundle clipped or omitted.

For a branch-dependent claim, `enclosing_if_branch` gives separate source locations for the nearest `if` condition and the selected operation, along with the `then` or `else` side. It is available when Appsectarium can place the selected operation in an explicit branch in C#, JavaScript, or TypeScript. Cite both locations when the claim depends on the condition. The cue describes source structure. Reachability and effective deployment policy still need evidence when they affect the verdict.

### Require specific proof for a claim

Pass `--claim-proof FILE` when bundling selected inventory IDs that have known proof requirements. Name each additional condition or deciding operation in the file using its repository path and inclusive source lines. Appsectarium adds the selected operation and any condition from the branch cue. Supply a governing condition explicitly when the cue is unavailable.

Use `review-bundles --project-run FILE --review-ids ID,ID --output DIR` to reopen selected requests from a matching restored case. The project supplies the source root and inventory, and the archive supplies any retained claim proof for those IDs.

```json
{
  "reviews": [
    {
      "review_id": "observation-review-example",
      "deciding_operations": [
        {"path": "Startup/Cookies.cs", "start_line": 18, "end_line": 18}
      ]
    }
  ]
}
```

The card and sweep show the resulting `claim_proof` locations. For an `issue` or `not_issue` verdict, cite every required range in the draft's `evidence` or through cited `decisive_artifacts` in a full response. Use `--source-root` for finalization, triage, and reports that validate these responses. The check binds the requirements to the bundle and validates the cited source at its exact location. Use `needs_review` and name the missing fact when the claim remains open. Choose the requirements based on the claim, including both operands for a comparison. The reviewer still judges whether the cited facts support the verdict.

The response schema binds responses to the source fingerprint, result count, review IDs, and selected anchors. The diff checks manifests against requests and identifies changes to content, membership, layout, or the review contract. Use `investigate review-bundle-triage` to bind answers, `review-bundle-finalize` to validate responses, and `review-bundle-summary` to inspect verdicts and remaining work. Use `investigate review-ledger --inventory DIR --history RUN_ROOT[,RUN_ROOT] --output ledger.json` to combine completed decisions from earlier runs. Each run supplies an inventory overview and bound requests. Conflicting decisions stay open.

## Open new source questions

Use `investigate source-review-plan ROOT --inventory DIR` for bounded assignments. The plan accounts for excluded supporting code such as schema-only EF migrations and passive C# data shapes. Add `--include-supporting-source true` to include it. A project close receipt supplies the broader inventory selection. A scoped receipt limits assignments to the source for its scoped or nominated review IDs.

Use `investigate source-review-check ROOT --inventory DIR --input admission.json` to check a proposal and its citations. Save admitted questions with `investigate source-review-admit ROOT --inventory DIR --input admission.json --output NEW_DIR`. The output includes the derived inventory, coverage, scan cache, and IDs for the new questions. Both commands accept a separate `--source-plan FILE`.

Use `investigate review-facts ROOT --inventory DIR --notes notes.json --output facts.json` to attach notes with a contract, statement, source citations, and remaining checks. Reopen with `--facts facts.json` to verify citations, or add `--contract` to select a set. Use `--runtime observations.json` in place of `--notes` for supplied Kotlin deployment observations. Ktor and Spring observations bind to the exact review, fingerprint, and cited source hashes. [Kotlin observation format](https://github.com/dotnetarium/appsectarium/blob/main/docs/kotlin-parity-audit.md#kotlin-runtime-observations)

### SQL review evidence

When a scan includes SQL files or SQL query observations, read `sql_assessment` in `overview.json`. Its `observed` counts cover the inventory snapshot, including fixed procedure names that have left both queues. Its `open_checks` are shared questions. They add no per-call reviews and survive closure of a caller's procedure-name question.

| Contract | Evidence to check |
| --- | --- |
| `sql:procedure_body` | When routine evidence exists, compare the source and deployed definition and review how the routine constructs statements. |
| `sql:value_binding` | Verify the provider's actual treatment of values at every execution boundary. |
| `sql:identifier_mapping` | Compare selectable names and sort options with the application's approved choices for that caller. |
| `sql:stored_data` | Trace who can write stored values, where they are read and how later statements use them. |
| `sql:permissions` | Compare the effective database principal, execution context and grants with the access policy. |

For example, save the following as `notes.json` for an inventory whose source contains the cited declaration.

```json
{
  "facts": [{
    "contract": "sql:procedure_body",
    "statement": "The source declares the Titles routine.",
    "citations": [{"path": "Library.sql", "start_line": 1, "end_line": 1}],
    "remaining_checks": ["Confirm the deployed definition and execution context."]
  }]
}
```

```sh
appsectarium investigate review-facts ROOT --inventory DIR --notes notes.json --output facts.json
appsectarium investigate review-facts ROOT --inventory DIR --facts facts.json --contract sql:procedure_body
```

The returned assessment marks `evidence_recorded` for checks with valid citations in the returned facts. The original overview stays unchanged. Reuse checks source and scanner fingerprints and the cited excerpts. A note can cover just one routine, so each question stays open for the reviewer to assess across the snapshot.

## Track and record work

Claim a prepared project before recording work. Start with expected generation zero on a fresh stream. The claim supplies the private owner and generation. Keep it with the attempt.

```sh
appsectarium state claim --project-run ../inventory/project-run.json --attempt-id review-1 \
  --expected-generation 0 --operation-key claim-1 > ../claim.json
appsectarium state plan-template --project-run ../inventory/project-run.json \
  --policy value --selection policy > ../plan.json
```

Adjust the plan to the scope and allowance, then submit it with `state plan --project-run FILE --claim CLAIM --input DRAFT --operation-key KEY`. By default the template selects every ID. Policy selection records initial deferrals. Changed paths start as unassessed, including deleted and unsupported paths. Replace a plan using `--expected-plan-id` with the ID from the previous receipt.

Use `--scope-review-ids FILE` to bind an exact scope from a JSON array of inventory IDs, including an empty array. Submit it with the first plan. Plan updates and receipt continuations preserve this set. Selected, deferred, and excluded IDs partition this scope. Status shows `scoped_review_ids` and `outside_scope_review_ids`, and work packages carry the same pinned scope.

Add `--skill-root DIR` to `state plan-template` to bind a plan to the reviewer package. The runtime contract captures its content hash, worker protocol, and research limits. It can include primary and expert provider contracts. Use `state runtime-template --skill-root DIR` to inspect it. Native AOT hashes the running executable. Framework-dependent runs bind the managed scanner and analysis dependencies.

Save `state work --project-run FILE --claim CLAIM` as a JSON work package. It binds review IDs, parent decisions, source, plan, pending evidence, and applicable knowledge. Select a subset with `--review-ids ID,ID`. Supply the same skill and provider contracts when taking work or recording against a runtime-bound plan.

Use `state allocate --project-run FILE --claim CLAIM --work-package FILE --worker LABEL --operation-key KEY` to reserve a package for a reviewer. Pass the assignment ID and original work package to `state record`. Use `state release` to free unfinished work. A tiered review can use `--review-execution FILE` with source-bound assessment files.

Record named open checks with `state pending` or `state pending-batch` and an `--input FILE` for the check on a decision or changed path. Attach the answer and current source lines with `state fact`. Use `state work --resume-only true` to get decisions with fresh evidence, then record the result.

Record the validated run and use the project reference returned by the receipt to close it. This example uses `jq` to read the new path.

```sh
appsectarium state record --project-run ../inventory/project-run.json --claim ../claim.json \
  --run ../review-run --work-package ../work.json --operation-key record-1 > ../record.json
appsectarium state end --project-run "$(jq -r .project_run ../record.json)" --claim ../claim.json \
  --status finished --operation-key close-1 > ../close.json
```

Use `state status` for the current plan, decisions, open questions, and changed-path accounting. `state history` includes earlier attempts, superseded decisions, and their provenance. Retry an interrupted operation with the same key and arguments to recover its receipt.

Use `attempt_status` to check whether the claim is still running. `completion` describes the current plan's selected, deferred, and pending work. Check the saved queue for the next eligible decision or named check under the preset.

### Start a new attempt after an update

If an unfinished plan was bound to an earlier scanner or skill, use `state status` to get the current generation. Claim a fresh attempt with that generation, a unique attempt ID, and `--retry true`. Prepare a new inventory first if the catalog or inventory format changed. Keep the same repository key, stream, and deployment.

```sh
appsectarium state claim --project-run FILE --attempt-id after-update \
  --expected-generation N --operation-key claim-after-update --retry true > ../updated-claim.json
appsectarium state plan-template --project-run FILE --skill-root DIR \
  --policy value --selection policy > ../updated-plan.json
appsectarium state plan --project-run FILE --claim ../updated-claim.json --skill-root DIR \
  --input ../updated-plan.json --operation-key plan-after-update
```

Use the `skill_root` printed by setup for `DIR`. The new work package loads applicable facts and threat-model checks. Use `state history` to read the earlier attempt and its decisions.

### Use an explicit journal

For a manual stream that started without a project receipt, use the inventory and repository key from bundle generation and keep the journal outside the source. Substitute the generation and owner from the claim. The .NET and v0.19.0 CLI can update the same manual stream.

```sh
appsectarium state claim --store ../journal --stream main --inventory ../inventory --source-root . \
  --attempt-id review-1 --expected-generation 0 --operation-key claim-1
appsectarium state record --store ../journal --stream main --inventory ../inventory --source-root . \
  --run ../review-run --generation 1 --owner "$OWNER" --operation-key record-1
appsectarium state end --store ../journal --stream main --repository-key "$REPO_KEY" --generation 1 \
  --owner "$OWNER" --operation-key close-1 --status finished
appsectarium state history --store ../journal --stream main --repository-key "$REPO_KEY"
```

## Expand an open Value plan

Fast uses the Value selection and Standard uses the Comprehensive selection. First work on the priority checks in exact batches. For Full, extend the scoped Comprehensive plan under the same claim and add the remaining named and modeled checks. [Preset selection rules](review-effort.md#decide-which-ids-enter-the-plan)

```sh
appsectarium state status --project-run "$PROJECT" > "$RUN/current-status.json"
appsectarium state plan-template --project-run "$PROJECT" \
  --policy full > "$RUN/full-plan.json"
appsectarium state plan --project-run "$PROJECT" --claim "$CLAIM" \
  --input "$RUN/full-plan.json" \
  --expected-plan-id "$(jq -r .completion.plan_id "$RUN/current-status.json")" \
  --operation-key plan-full-1
```

For a pinned plan, pass its original `--scope-review-ids FILE` when generating the expanded draft. Keep the applicable change-pass results. Save the planned model checkpoint before requesting exact work from the Full plan. [Checkpoint a Full review](review-memory.md#checkpoint-a-full-review)

## Continue from a saved close

```sh
appsectarium state claim --close-receipt FILE --attempt-id ID --operation-key KEY
```

The claim checks the report, source snapshot, and journal sequence. For Standard or Full after a closed Value plan, add `--policy comprehensive` to extend the native selection within its repository or pinned scope. For Full after a closed Standard plan, claim its latest close and register the Full draft as an update of the inherited plan. If the plan binds a reviewer contract, use the original scanner and saved reviewer binding. When an older Changed or Impact plan has no explicit scope, expand its active plan or claim a fresh attempt on that scoped inventory and account for its change pass. [Threat-model checks](review-memory.md#keep-a-threat-model)

Use `--verify-review-ids ID,ID` to verify exact in-plan decisions admitted in
any batch of the closed manual generation. The claim preserves the scope and
the work package exposes all current heads for each nominated decision.
Use [the review workflow](review-effort.md) to select deciding questions.

The compatibility option `--fast-review-ids ID,ID` selects sole current heads
from the frozen report attached to the receipt. Native nomination claims use
`audit_mode: fast` in status. Keep the original receipt for the broader scope
and report verdict updates by exact review ID.

## Export a standalone or partial report

Pass `--run DIR --source-root ROOT` or an admitted `--project-run FILE` to build findings from saved requests and validated responses. Use `--allow-partial true` to export completed bundles and account for outstanding reviews.

```sh
appsectarium report --run review-run --source-root . --format json --output findings.json
appsectarium report --close-receipt close.json --format json-sarif \
  --sarif-category mehscan/triaged --sarif-run-id attempt-2 --output export.json
```

[Report formats and verification status](review.md#export-a-report)
