# Review source and publish a report

A scan collects observations and leads. A review checks what the source actually supports, records decisions and citations, and keeps unanswered questions visible. Use the CLI for the source inventory and the report. Use a coding agent or your own reviewer to answer the questions.

## Use the agent skill

Connect your agent to the authorized checkout and activate Appsectarium for a defensive static review.
Pick Fast, Standard, or Full and give it a repository, PR, or delta. For a PR, give
the base and target. For a retained delta, give the baseline receipt and
current revision. For later verification, give the latest close receipt
and the questions with new evidence. Ask for an Independent Audit when
you want an independent reassessment of saved decisions. [First review with an agent](local-mcp.md#run-your-first-review) · [Static review scope](review-effort.md#static-review-scope)

Use the skill's invoking-session workflow for interactive review. For explicitly requested automation, pass the extracted `appsectarium` executable to the optional review worker with `--scanner`. The upstream guides describe how to configure the worker and advisory GitHub Action. Use `appsectarium` in their CLI examples. [Review worker](https://github.com/meh-security/mehscan/blob/v0.20.0/docs/review-worker.md) · [GitHub Action](https://github.com/meh-security/mehscan/blob/v0.20.0/docs/github-action.md)

## Prepare a review project

Use a saved project when reviewing successive versions of the same source. Put the project configuration and artifacts outside the scan root. For example, save this as `../review/project.json`.

```json
{
  "repository_key": "team:orders",
  "stream": "main"
}
```

```sh
appsectarium project prepare . --config ../review/project.json --output ../review/inventory \
  --all-marker-pages true --memory-mode persistent
```

This records the source snapshot and writes one inventory and `project-run.json` for all presets. Give that project reference to the reviewer. Keep the repository key, stream, and persistent memory store for follow-ups. Choose `--memory-mode temporary` when you want a one-off run. [Keep a saved review](review-memory.md#keep-the-review-context)

To start from an existing inventory, build it with a stable key and bind it to the review stream. Git-backed inventories need the explicit key at creation time.

```sh
appsectarium investigate review-inventory . --repository-key team:orders --output ../review/existing \
  --all-marker-pages true
appsectarium project bind --source-root . --inventory ../review/existing --stream main --memory-mode persistent
```

Use the returned path with `appsectarium project resolve --project-run FILE`. An inventory records the scan, stable review IDs, source scope, admission, and coverage. For a changed scope, pass `--files-from PATH` or `--changed-from REF` plus the appropriate `--diff-mode` to the inventory command. The combined inventory admits all eligible markers within that scope. Existing paged inventories support `investigate review-inventory ROOT --continue-from DIR --marker-page N --output NEXT_DIR` for standalone page inspection. The overview tracks recognized, admitted, and deferred markers, and records `all_pages` for a combined inventory. [Resume a review](review-effort.md#start-or-resume)

Use `state plan-template --project-run FILE --policy value --selection policy` for Fast. Use `--policy comprehensive` for Standard and the initial Full plan. Keep the selected IDs in the plan and use the queue to order exact batches. Full adds modeled and named source checks across the pinned scope. [Preset selection rules](review-effort.md#decide-which-ids-enter-the-plan) · [Native planning](review-cli.md#track-and-record-work)

In Razor views, the scanner can deprioritize a standalone `Html.Raw` call that fills a quoted JavaScript string with `Url.RouteUrl("Books")` or `Url.Action("List", "Books", null)`. These calls have fixed names and no explicit dynamic route values. Full still checks the URL helper, ambient route values, path base and final string encoding. Deferral leaves the review ID and scanner evidence available.

## Export a report

After the reviewer records the results and closes the attempt, use the close receipt.

```sh
appsectarium report --close-receipt ../review/close.json --format markdown --output ../review/review.md
appsectarium report --close-receipt ../review/close.json --format sarif --output ../review/findings.sarif
```

The receipt binds the export to the exact admitted project report, attempt generation, and findings digest. JSON includes every verdict. Markdown puts unresolved checks first and retains individual finding locations. SARIF 2.1.0 exports confirmed findings with source paths and fingerprints. Use `--scope-label`, `--project`, or `--revision` to set the handoff labels.

Use `state status --project-run FILE` during the review to see current decisions, remaining source checks, and coverage. A saved close records the attempt. The verification field answers whether the required checks were supported by current recorded evidence. Read `completion.verification_complete` in state status, `verification_complete` in the JSON report or SARIF `publication`, and the verification status in Markdown. Pending questions, unassessed paths, and unfinished modeled checks can keep verification open in a sealed attempt. Keep the journal and memory alongside the receipt to render modeled outcomes later.

[CLI reference for manual reviews](review-cli.md) · [Documentation index](README.md)
