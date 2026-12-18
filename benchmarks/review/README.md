# Review comparison tools

These Python 3 scripts measure elapsed time and compare saved review metadata. They use only the standard library. Run the examples from the repository root.

## Review effort

Both tools accept `--effort fast`, `--effort standard` (default) or `--effort full`. The alias `--mode` is equivalent. See [Choose an effort](../../docs/review-effort.md#choose-an-effort).

| Effort | What an inventory can measure |
| --- | --- |
| Fast | Initial native IDs after priority deferrals |
| Standard | Initial native IDs after scope exclusions |
| Full | The same initial native IDs as Standard. Further named work, modeling and coverage checks require separate records. |

The report sets `scope` to `native_inventory_only`. Matching Standard and Full counts are expected. These counts cannot establish completion of any review.

## Check existing paired timings

```sh
python3 benchmarks/review/timing.py report benchmarks/scan/language-pass-refactor.csv \
  --recheck benchmarks/scan/language-pass-four-worker-repeat.csv
```

Provide at least three complete pairs per workload and worker count. Required columns are `workload,jobs,pair,engine,wall_ms`. Use a positive integer for `jobs` and `pair`. Engine names are `baseline` and `candidate`. Optional columns `workflow`, `mode` and `build` keep different conditions separate. Use the same dimensions in both files. Only include successful runs. Use the original baseline again for cumulative comparisons.

The report gives both medians and the largest candidate minus baseline time in milliseconds. Every pair counts, even when the median improves. A delta of exactly 1,000 ms passes. A larger delta needs a recheck of that case. The report preserves the initial spike alongside the repeat.

| Status | Action |
|---|---|
| ok | No pair exceeded one second. |
| recheck | Inspect the host and implementation, then repeat that case. |
| isolated_spike | Record the initial spike and any known cause. The repeat stayed within the limit. |
| revise | The increase recurred. Optimize or reduce scope and retest. |

## Measure two offline jobs

```sh
python3 benchmarks/review/timing.py run --baseline ./export-before --candidate ./export-after \
  --jobs 4 --effort standard --workload sample --workflow export --output /tmp/export-results > summary.csv
```

Supply two local executables that accept one empty output directory as their argument. Each job must validate its output and exit nonzero on failure. Standard output is discarded. Configure identical input, worker count and settings in the jobs. Set the same effort in both jobs. The runner records the effort in the CSV mode column and keeps rechecks separate by mode. The labels describe those settings. Choose a new output directory outside the project.

The runner warms each job once, times three pairs in alternating order, and automatically runs three more in reverse order on a breach. It times the entire job. To compare separate workflow steps use saved measurements labeled by step. It preserves raw timings in `samples.csv` and, on a repeat, `recheck.csv`. Only the first measured output pair of each batch is kept. Both timing commands exit 1 for recheck or revise and 2 for bad input or job failure.

## Compare saved inventories

```sh
python3 benchmarks/review/inventory.py --effort standard --before /tmp/export-results/samples-1-baseline \
  --after /tmp/export-results/samples-1-candidate > changes.json
```

Use complete v38 `inventory.json` exports from `investigate review-inventory` before source-question admission. Pass the summary files or their directories. If separate marker pages exist, list them in order starting at page zero after each flag. Use pages from the same export sequence. The tool checks that the recorded source, scope, repository and coverage match across pages, and rejects incomplete continuations and duplicate IDs. It compares stored entries and five file coverage counters. The JSON field `native_counts_by_effort` reports Fast, Standard and Full separately. The chosen effort controls avoided-time accounting. The comparison retains changes across all three efforts so a move between queues stays visible. It does not compare source text, raw evidence, rendered questions, ledger decisions or reopened reviews. A field change is a prompt for human review.

Exit 0 means unchanged, 1 means differences to inspect, and 2 means input error. The JSON reports each affected ID once. To record review effort, fill in only `label` and `seconds` in a copy of the JSON. Rerun with the same inputs and `--annotations edited.json`. Labels are `valid`, `unresolved` or `wrong premise`. Use whole nonnegative seconds. Leave unknown values null. The comparison digest ties labels to the exact entries that changed, even if the same field changed twice. Regenerate reports from older versions before adding labels. The effort must match when reusing annotations.

Count a confirmed wrong-premise removal once if the ID was present in the chosen effort. Moving an existing ID between efforts does not count as a removal. Missing durations contribute no time. This is a gross estimate. Check for replacement IDs and additional work before claiming a net saving.

## Tests

```sh
python3 -B -m unittest discover -s benchmarks/review -v
```
