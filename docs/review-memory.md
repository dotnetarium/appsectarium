# Reuse review memory

Appsectarium keeps the evidence behind a review together with the reviewer's answer. A later reviewer can reuse applicable decisions, see which supporting facts changed, and pick up questions that were left open. You can start with a scanner candidate, a source question, a threat model, or a lead from another tool.

## Keep the review context

Use a stable repository key, stream, and persistent memory store. Keep the attempt directory, project run, close receipt, journal, and local database. Reuse the same deployment ID when the review is about a named environment.

Set `APPSECTARIUM_STATE_HOME` to an absolute directory to choose where local state lives. Appsectarium still accepts the earlier `MEHSCAN_STATE_HOME` setting and finds existing projects in their earlier default directory. The rename preserves review IDs, evidence fingerprints, and archive formats.

`appsectarium memory location --source-root ROOT --inventory DIR` shows the journal and database paths. `appsectarium memory snapshot --source-root ROOT --inventory DIR` records file hashes and a source fingerprint. Add `--base ID` to list added, modified, and removed files relative to an earlier snapshot.

For repeated scans of C# source, pass `--syntax-cache DIR` to `project prepare` or `investigate review-inventory`. Use a local directory outside the source tree and project output. Appsectarium reuses parses for identical source bytes and the same parser build, then rebuilds project context and applies the active rules. Receipts report hits and parser calls. Missing, incompatible, or damaged entries trigger a fresh parse. The directory can be deleted to reclaim space.

## See what needs another look

Save a baseline before changing the baseline checkout. Use the retained close for the broadest applicable scope, including a partial close. Keep later verification receipts with the decisions they updated. Prepare the new inventory against the same repository, stream, deployment, and memory store.

```sh
appsectarium memory review-delta --close-receipt ../base/close.json > ../review-baseline.json
appsectarium memory review-delta --project-run ../head/project-run.json --baseline ../review-baseline.json
```

Use `review_queue.initial_review` for candidates without a retained decision, `review_queue.follow_up` for unsettled decisions, and `review_queue.revalidate` for prior decisions with changed dependencies, premises, or bindings. A follow-up includes its prior decision ID and any retained trace questions in `dependencies.questions`. Keep that investigation focused on the recorded missing fact.

Carry `dependencies_unchanged` decisions as prior evidence. Keep adjacent questions from `reviewer_origin_leads` with the originating trace and review them on their own evidence. Unmatched prior reviews stay visible in `unmatched_baseline_reviews`. The combined `review_ids_to_recheck` array remains available to existing callers. [Review and record results](review.md)

Use `affected_review_ids` for the scope of a delta review. It includes new
and changed relationships and decisions with changed evidence or premises.
Unchanged pending and unassessed work remains visible in `reviews` and
`review_queue`. Use `changed_paths` to account for captured source paths
with or without leads. Save the affected IDs as a JSON array and pass it to
`state plan-template --scope-review-ids FILE`. [Effort and delta scope](review-effort.md)

New inventories store an evidence digest for each admitted mutation marker, including markers added after the language scan. An exact snapshot-bound C# operation marker can locate a prior answer by its review ID and identical signal. The delta still checks the marker's recorded dependencies and premises. Older inventories with no recorded signal still require a recheck, as do pending decisions and limited marker pages. Keep historical baselines intact.

JavaScript, TypeScript, and TSX direct arguments of a uniquely identified call can retain identity through their argument position. Duplicate calls and older baselines with different subject keys can require a recheck.

## Keep a threat model

Use the model to record who can cross a trust boundary, what they can reach, and which checks establish the controls. A useful check names a specific flow and asks one question a reviewer can settle from source or supplied evidence. For an account update, you might record the authenticated caller, the route, the account record, and the write. A check asks whether every handler verifies ownership before it writes. Cite the deciding condition and the operation it controls. If managed gateway policy matters, bind the check to that deployment and record which supplied configuration artifact would decide it. [Static review scope](review-effort.md#static-review-scope)

### Checkpoint a Full review

Use a persistent project. For Full, expand an open priority plan or continue from its latest eligible close. A manual `state plan-template --project-run FILE --policy full` on a persistent project requires a model checkpoint by default. If the source walkthrough establishes that there are no model checks, set `modeling.status` to `not_applicable` and add a `modeling.reason` in the plan draft before registering it. For a receipt continuation, register the plan as an update of the inherited plan. Preserve its `modeling` field across later plan updates. This workflow also applies when there are zero native assessments. [Expand an open plan](review-cli.md#expand-an-open-value-plan) · [Continue from a saved close](review-cli.md#continue-from-a-saved-close)

Prepare a model using the [threat-model schema](https://github.com/dotnetarium/appsectarium/blob/main/Appsectarium.Core/Contracts/threat-model.schema.json). Get the `repository_key` from `state status` and set `source_revision` to the `source_fingerprint` from `memory snapshot` on that inventory. Set `origin.kind` to `comprehensive_follow_up`, `origin.run_id` to the current attempt ID, and `origin.plan_id` to `result.plan_id` in the plan receipt. For in-place expansion, `origin.parent_attempt_id` is the same attempt. For a closed review continuation, use the parent attempt ID from `state history`, including the Fast attempt if its close supplied the handoff.

```sh
appsectarium state model-checkpoint --project-run "$PROJECT" --claim "$CLAIM" \
  --input "$RUN/model.json" --operation-key "$CHECKPOINT_KEY"
```

Start with `scope.state` set to `planned` and a null `parent_revision`. After saving it, obtain the exact native batch with `state work` and the current model check bases with `memory model-work --project-run "$PROJECT"`. Add checkpoints as checks are settled. Keep previous flows and check IDs, and link each new revision to its predecessor with a new `origin.checkpoint_id`. Cite applicable evidence for answers and exclusions. Before the `finished` checkpoint, give unfinished checks a disposition with the specific missing fact or reason for deferral. A guarded Full plan keeps its claim open if asked to finish before the final checkpoint or before the selected work and changed paths are accounted for. Resume with `state status` and retry the same write with its original key and input.

The close receipt pins the exact model ID and revision under `result.threat_model`. Read that original model through its receipt or with `memory model-list --model ID --revision REV`. A later verification close describes its selected decisions. Use the original receipt to report the model and its pending checks.

For an explicitly requested worker continuation, supply the expanded `--work-plan` and `--threat-model MODEL.json`. Keep the work-plan ID and question on each investigated flow and check. The modeled worker continuation uses a separate invocation from an audit.

### Import or update a model

```sh
appsectarium memory model-import --source-root . --inventory ../inventory --input ../model.json
appsectarium memory model-list --source-root . --inventory ../inventory --model MODEL_ID
appsectarium memory model-list --source-root . --inventory ../inventory --model MODEL_ID --revision REV
```

Use source-relative paths for citations. Put deployment artifacts beside the input model and reference them by relative path and SHA-256. Appsectarium checks citations and deployment scopes and retains the original model and artifact bytes. An update names the current head as its parent. Retrying the same import returns the stored revision. The archive also carries the schema under `schemas/`. [Threat-model schema](https://github.com/dotnetarium/appsectarium/blob/main/Appsectarium.Core/Contracts/threat-model.schema.json)

Bind the project with `project bind --deployment ID` or set `deployment` in the project configuration. A work package includes source-only checks and checks for the bound deployment. Projects without a deployment receive source-only checks. Model checks can appear even with zero native review IDs. The work package includes applicable model checks and puts open checks first.

### Record an answer

```sh
appsectarium memory model-work --project-run ../inventory/project-run.json --model MODEL_ID
appsectarium memory model-decide --project-run ../inventory/project-run.json --input ../decision.json
```

Use `model-work` to read the check revision, available evidence, and pending reason. Include its `basis_id` and copy `last_decision_id` to `parent_decision_id` in an attributed decision. A deployment check requires current evidence for that deployment. Changes to a requirement, its deciding source ranges, or an artifact can reopen the check. A deferred check with changed evidence exposes its earlier question under `historical_missing_fact`. Use `--history true` with `model-work` to read earlier decisions and their evidence. [Model decision schema](https://github.com/dotnetarium/appsectarium/blob/main/Appsectarium.Core/Contracts/model-decision.schema.json)

Save the model baseline before changing source, models, evidence, or catalogs. Compare against the same repository, stream, and deployment.

```sh
appsectarium memory model-delta --project-run ../base/project-run.json > ../model-baseline.json
appsectarium memory model-delta --project-run ../head/project-run.json --baseline ../model-baseline.json
```

Read `checks_to_review` for new and pending checks, changed evidence and linked reviews, and checks missing from the current model. Verify intentional retirements. A catalog revision change also flags checks that depend on linked reviews. Deltas are previews. Use normal review work to investigate and record answers. The local store can retain deployment-bound decisions. Shared publication currently accepts source-only reviews.

## Verify leads from another scanner

Import SARIF 2.1.0 against a saved inventory. Appsectarium retains the original results, artifact digest, and stable origin IDs, including on repeat imports. A source location binds when the run identifies one applicable revision and the path and range match the inventory. A verified binding carries the file SHA-256. Stale evidence or unresolved URI bases leave the lead open and unbound. Listing leads rechecks those bindings.

```sh
appsectarium memory lead-import --source-root . --inventory ../inventory --sarif ../results.sarif
appsectarium memory lead-list --source-root . --inventory ../inventory --artifact SHA256
appsectarium memory lead-match --project-run ../inventory/project-run.json --artifact SHA256
```

Use the match suggestions and the source to decide what each claim needs. A candidate at the same line can describe a different operation. Match to a uniquely scoped existing review with an applicable decision, open a source question, request reassessment, or keep the claim unresolved. For an open question, get the assignment ID and citations with `investigate source-review-plan`. Submit the attributed request and choose an output directory when opening source work. [Lead match request schema](https://github.com/dotnetarium/appsectarium/blob/main/Appsectarium.Core/Contracts/lead-match.schema.json)

```sh
appsectarium memory lead-match --project-run ../inventory/project-run.json --artifact SHA256 \
  --input ../matches.json --output ../matched-inventory
```

The receipt identifies the derived run and its new review IDs. Work packages include saved links under `payload.knowledge.lead_matches`. A reassessment is a premise for the affected review. Record its answer and any supersession using `state record`. If the review exposes a recurring detection gap, retain feedback with the accepted decision and test coverage. [Record rule, relationship, or selection feedback](https://github.com/dotnetarium/appsectarium/blob/main/docs/rule-catalog.md#retain-detection-feedback-from-a-reviewed-case)

### Ask a reviewer for a lead proposal

Prepare one claim as a packet containing the original message, verified scopes, bounded excerpts, and possible review IDs. Add `--threat-model MODEL_ID` to include applicable flows and checks.

```sh
appsectarium memory lead-propose --project-run ../inventory/project-run.json --artifact SHA256 \
  --origin ORIGIN_ID --threat-model MODEL_ID > ../proposal-packet.json
appsectarium memory lead-propose --project-run ../inventory/project-run.json --artifact SHA256 \
  --origin ORIGIN_ID --threat-model MODEL_ID --packet ../proposal-packet.json \
  --input ../proposal-response.json --model MODEL_VERSION > ../proposal-receipt.json
```

The reviewer returns `packet_id` and `match_request`, optionally with `model_links` naming a `claim_id`, `model_candidate_id`, and reason. Validation returns a `proposal_only` receipt with content hashes, the reviewer contract version, and dispositions. Keep the packet, response, and receipt to reproduce the proposal. Review it, attribute the match request, and submit it with `lead-match`. The model maintainer can separately act on suggested model links.

A model or SARIF source revision can use the `source_fingerprint` from `memory snapshot`, an exact Git HEAD commit, or a `sha256:` digest of the UTF-8 path-and-hash manifest. The manifest orders source-relative paths by Unicode scalar value and writes each path, tab, lowercase SHA-256, and newline. Git-based citations must also match the commit's file bytes.

## Retain and move a review case

| Task | Command |
| --- | --- |
| Find eligible decisions from an earlier finished generation | `memory prepare` with the active generation, owner, source, inventory, store, stream, and skill root. The receipt separates reused and remaining IDs. Reuse checks the source, plan, runtime, and applicable knowledge. |
| Select a retained batch yourself | `memory reuse` with the explicit batch and work package. |
| Retain a closed generation | `memory retain --source-root ROOT --inventory DIR --state-store DIR --stream STREAM --generation N`. You can also retain at `state end` with `--source-root ROOT --inventory DIR` and an optional `--memory-store FILE`. If retention reports `pending`, retry the same close to recover the original generation's retention. |
| Read a retained batch | `memory export --close-receipt FILE` checks the receipt, journal, findings, snapshot, and batch. Select a batch directly with `--source-root ROOT --inventory DIR --stream STREAM --batch ID` and optional `--store FILE`. |
| Read the latest generation for a snapshot | `memory assessments --source-root ROOT --inventory DIR --stream STREAM` returns decisions, citations, and open questions. |
| Compare stored dependencies with a fresh inventory | `memory compare --source-root ROOT --inventory DIR --stream STREAM --batch ID` shows changed files and excerpts, and which files reference each tracked identifier. |

To move a complete case between checkouts, export its memory, models, external artifacts, detector feedback, and native review history.

```sh
appsectarium memory case-export --project-run ../inventory/project-run.json --output ../case.json
appsectarium memory case-restore --project-run ../fresh/project-run.json --input ../case.json
appsectarium memory case-history --project-run ../fresh/project-run.json
appsectarium memory case-open --project-run ../fresh/project-run.json --output ../restored-questions
```

Restore into a fresh persistent project with the same repository identity, repository-relative scope, stream, and deployment. Checkout paths can differ. Restore validates references before committing in one transaction. An exact retry returns the same archive ID. The archive can contain source excerpts and deployment evidence.

On the matching snapshot, `case-open` builds an inventory from archived source questions. Use its returned project run for subsequent work. Changed checkouts retain history and flag stale references for reassessment.

New case exports include retained dependency observations for finished and partial batches on the exported source snapshot. After restore, the original `review-delta` baseline file works with the restored store. The baseline file supplies the original review inventory and review premises, and the case supplies the retained comparison evidence. An older archive without those observations can still restore review history and threat models.

For reproducible quality comparisons, retain the pinned source, scanner version, inventory including `scan-cache.json`, case export, baseline, and review bundles together. Verify a restore into a fresh store by comparing the re-exported case and the same baseline comparison. To replay local receipt operations, also keep the original project run, close receipts, journal including manual admissions, and a consistent SQLite backup. Close active attempts before backing up. Protect these files as private review data. [Turso sharing](review-sharing-dotnet.md) publishes source assessments and their dependencies. It does not back up local attempts, working files, or complete case history.

Build selected bundles from the restored project run to recover archived claim-proof requirements. Reusing these requirements needs the original source and matching review identity. Supply `--claim-proof` for a newly established proof selection when the source, inventory, or archived proof availability changes.

```bash
appsectarium investigate review-bundles --project-run ../restored-questions/project-run.json \
  --review-ids ID --output ../restored-bundles
```

## Record a source fact or share review context

Use `memory knowledge-put --source-root ROOT --inventory DIR --input FILE` to record an attributed assertion, inference, or source observation. The input includes `key`, `author`, `origin`, and `statement`. Cite inventory paths in `source_paths` for a source observation. The receipt identifies the new revision and affected reviews. Supply `parent_revision` when updating an item. Read its history with `memory knowledge-list --history true`, or withdraw a revision with `memory knowledge-withdraw --item ID --author NAME --expected-revision ID`. Use the same source root and inventory for each command. All accept `--store FILE`.

For a local shared-fact cache, `memory shared-facts --source-root ROOT --inventory DIR --store FILE` reads the audience and import cursor. Add `--input PAGE` to apply attributed fact revisions. Appsectarium rechecks applicable revisions at work preparation, admission, and close.

For shared review publication and legacy archive import, see [Share and migrate review memory](review-sharing-dotnet.md).
