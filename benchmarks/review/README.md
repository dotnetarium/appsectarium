# Review comparison tools

These Python 3 scripts measure elapsed time and compare saved review metadata. They use only the standard library. Run the examples from the repository root.

## Check existing paired timings

```sh
python3 benchmarks/review/timing.py report benchmarks/scan/language-pass-refactor.csv \
  --recheck benchmarks/scan/language-pass-four-worker-repeat.csv
```

Provide at least three complete pairs per workload and worker count. Required columns are `workload,jobs,pair,engine,wall_ms`. Engine names are `baseline` and `candidate`. Optional columns `workflow`, `mode` and `build` keep different conditions separate. Use the same dimensions in both files. Only include successful runs. Use the original baseline again for cumulative comparisons.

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
  --jobs 4 --workload sample --workflow export --output /tmp/export-results > summary.csv
```

Supply two local executables that accept one empty output directory as their argument. Each job must validate its output and exit nonzero on failure. Standard output is discarded. Configure identical input, worker count and settings in the jobs. The labels describe those settings. Choose a new output directory outside the project.

The runner warms each job once, times three pairs in alternating order, and automatically runs three more in reverse order on a breach. It times the entire job. To compare separate workflow steps use saved measurements labeled by step. It preserves raw timings in `samples.csv` and, on a repeat, `recheck.csv`. Only the first measured output pair of each batch is kept. Both timing commands exit 1 for recheck or revise and 2 for bad input or job failure.

## Compare saved inventories

```sh
python3 benchmarks/review/inventory.py --before /tmp/export-results/samples-1-baseline \
  --after /tmp/export-results/samples-1-candidate > changes.json
```

Use complete v38 `inventory.json` summaries or their directories. If separate marker pages exist, list them in order starting at page zero after each flag. Mixed snapshots, incomplete continuations and duplicate IDs fail validation. The tool compares stored entries and five file coverage counters. It computes Value and Comprehensive membership separately, matching unfiltered inventories without a ledger. It does not compare source text, raw evidence, rendered questions, ledger decisions or reopened reviews. A field change is a prompt for human review.

Exit 0 means unchanged, 1 means differences to inspect, and 2 means input error. The JSON reports each affected ID once. To record review effort, fill in only `label` and `seconds` in a copy of the JSON. Rerun with the same inputs and `--annotations edited.json`. Labels are `valid`, `unresolved` or `wrong premise`. Use whole nonnegative seconds. Leave unknown values null. The comparison digest ties labels to the exact entries that changed, even if the same field changed twice. Regenerate older reports without a digest before adding labels.

Only confirmed wrong-premise removals previously in at least one policy count toward avoided minutes. Reclassification within a policy and movement between policies do not qualify. Missing durations contribute no time. This is a gross estimate. Check for replacement IDs and additional work before claiming a net saving.

## Tests

```sh
python3 -B -m unittest discover -s benchmarks/review -v
```
