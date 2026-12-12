# Review source and publish a report

A scan collects observations and leads. A review checks what the source actually supports, records decisions and citations, and keeps unanswered questions visible. Use the CLI for the source inventory and the report. Use a coding agent or your own reviewer to answer the questions.

## Use the agent skill

Connect your agent to the checkout and activate its Appsectarium skill. The quickstart includes a Value prompt and the files to keep for follow-up. [First review with an agent](local-mcp.md#run-your-first-review)

| When you want to… | Ask for… |
| --- | --- |
| Start with the highest-value work | **Value**. Prioritize strong evidence and the named checks that matter to this project. |
| Assess more of the agreed scope | **Comprehensive**. Start with Value priorities, then work through broader scoped questions and account for what remains. |
| Verify specific proof in a saved result | **Fast audit**. Check a concrete citation, condition, or scope question. |
| Get an independent reassessment | **Full audit**. Reassess the selected saved results against the source. |

For a local change or PR, give the agent the base and target, and ask it to account for changed paths even if the scanner returns zero leads. For a named follow-up, give it the prior close receipt and the questions you want it to settle. A Comprehensive follow-up can persist a structured threat model with flows, checks, exclusions, and deferred work. [Threat models](review-memory.md#keep-a-threat-model)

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
appsectarium project prepare . --config ../review/project.json --output ../review/inventory
```

This records the source snapshot and writes the inventory and `project-run.json`. Give that project reference to the reviewer. Keep the repository key, stream, and memory store for follow-ups. For a one-off run use `--memory-mode temporary`. [Keep a saved review](review-memory.md#keep-the-review-context)

To start from an existing inventory, build it with a stable key and bind it to the review stream. Git-backed inventories need the explicit key at creation time.

```sh
appsectarium investigate review-inventory . --repository-key team:orders --output ../review/existing
appsectarium project bind --source-root . --inventory ../review/existing --stream main
```

Use the returned path with `appsectarium project resolve --project-run FILE`. An inventory records the scan, stable review IDs, source scope, admission, and coverage. For a changed scope, pass `--files-from PATH` or `--changed-from REF` plus the appropriate `--diff-mode` to the inventory command. For large ASP.NET inventories, `investigate review-inventory ROOT --continue-from DIR --marker-page N --output NEXT_DIR` opens another page of mutation-handler questions. The overview tracks recognized, admitted, and deferred markers.

To apply inventory priorities, use `state plan-template --project-run FILE --policy value --selection policy`. Inspect `deferred_review_ids` for the reason behind each deferral. Comprehensive includes deferred questions. The default `--selection all` keeps them in the initial plan.

In Razor views, Value can defer a standalone `Html.Raw` call that fills a quoted JavaScript string with `Url.RouteUrl("Books")` or `Url.Action("List", "Books", null)`. These calls have fixed names and no explicit dynamic route values. Comprehensive still checks the URL helper, ambient route values, path base and final string encoding. Deferral leaves the review ID and scanner evidence intact.

## Export a report

After the reviewer records the results and closes the attempt, use the close receipt.

```sh
appsectarium report --close-receipt ../review/close.json --format markdown --output ../review/review.md
appsectarium report --close-receipt ../review/close.json --format sarif --output ../review/findings.sarif
```

The receipt binds the export to the exact admitted project report, attempt generation, and findings digest. JSON includes every verdict. Markdown puts unresolved checks first and retains individual finding locations. SARIF 2.1.0 exports confirmed findings with source paths and fingerprints. Use `--scope-label`, `--project`, or `--revision` to set the handoff labels.

Use `state status --project-run FILE` during the review to see current decisions, remaining source checks, and coverage. A saved close records the attempt. The verification field answers whether the required checks were supported by current recorded evidence. Read `completion.verification_complete` in state status, `verification_complete` in the JSON report or SARIF `publication`, and the verification status in Markdown. Pending questions, unassessed paths, and unfinished modeled checks can keep verification open in a sealed attempt. Keep the journal and memory alongside the receipt to render modeled outcomes later.

[CLI reference for manual reviews](review-cli.md) · [Documentation index](README.md)
