# Java and Kotlin review precision — implementation plan

Based on `main` at `01e0085d`. The [comparison tools](../benchmarks/review/README.md) are available. JVM behavior changes and application benchmarks remain pending.

**Start with one Java Spring MVC project and one question.** How often does a handler name lead to a state-change review when the handler only builds a response? Check existing reviews before adding diagnostics or changing behavior.

## 1. Find a recurring source of wasted review time

Use a saved Spring MVC inventory if available. Start with Petclinic. Switch to a larger Spring application if it has too few examples. Inspect up to 10 relevant questions across the available pages. Count a review ID once even if both Value and Comprehensive include it.

Mark each question **valid**, **wrong premise** or **unresolved**. A real write with adequate controls is valid. A repeated question is duplicate work. Neither counts as a false positive.

Record the reason and roughly how long the unnecessary reviews took. If the same mistake recurs, pick the smallest change that addresses it. If it occurs only once, check another project before investing. Skip a separate explanation feature unless the existing review material makes the reason hard to determine.

## 2. Make one change at a time

| Order | Scope | What to check |
|---|---|---|
| 1 | Java Spring MVC | Compare a response-only handler, a real Spring Data write and a call whose behavior is unknown. Keep the last two questions open. |
| 2 | Kotlin Spring on Komga | Check whether temporary response changes cause repeated unnecessary reviews. Preserve questions about shared state and service writes. |
| 3 | Kotlin Ktor on Ktor samples or KotlinConf | Check the same premise independently. Skip implementation if the issue does not recur. |

Use Fineract for JAX-RS if shared Java code changes. Defer broader flow tracking and new framework support until the review data justifies them.

The [C# audit](dotnet-parity-audit.md#coverage-and-review-comparison) illustrates how to remove a redundant question while preserving raw evidence. The [Java audit](java-parity-audit.md#api-ownership-follow-up) and [Kotlin audit](kotlin-parity-audit.md#caller-context-spring-writes-and-nio-channels) document existing behavior. Their historical counts measure review volume. False positives require individual assessment.

## 3. Check correctness and runtime together

For each change, use one representative project per affected framework. Save the inventories from the timed runs so they also serve as the correctness check.

- **Compare outcomes.** Compare all review IDs across all pages of each policy separately. Inspect every added, removed or materially changed question once. Keep valid and unresolved questions, unrelated decisions and raw evidence intact. Check file coverage and parse failures. Run the affected regression tests.
- **Time the affected workflow.** For review changes, time fresh inventory creation through the completed review listing. Record the inventory completion time during the same run. Time standalone scanning separately when scan code changes. At release, include standalone scanning and both policy workflows.
- **Use three pairs.** A is the last accepted build and B is the proposed build. Use the same project revision, quiet host, Release Native AOT settings, four workers and output options. Warm each build once. Alternate A/B, B/A, A/B with fresh processes and empty output directories. Retain raw times. Repeat incomplete pairs after resolving failures.
- **Recheck every slowdown over one second.** For each project and timed step, compare B minus A before rounding. If any pair exceeds 1,000 ms, inspect the implementation and host load, then repeat three pairs for that case only. Keep the original spike in the report even if the median looks fine. If it recurs, optimize or reduce scope and retest before shipping. If it clears, record the isolated spike and any known cause.

## 4. Ship or defer

At release, compare the combined changes with the original baseline on the affected projects and one additional application where possible. Apply the same one-second rule to catch cumulative cost. Reuse previous results when the builds, inputs and workflow are identical.

Ship a reduction only if it saves review time, loses no valid or unresolved questions in the comparison and passes the runtime check. If the benefit is unclear, defer it.

Record one line per project and workflow with before/after median time, worst paired slowdown, recheck outcome, confirmed unnecessary questions removed, estimated review minutes saved and decision. Keep the raw timings alongside it.
