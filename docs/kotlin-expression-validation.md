# Kotlin expression validation on seven projects

**Keep the Kotlin source root fix. Defer row 9 until a mixed Java and Kotlin project demonstrates the need.** Kotlin files under Java source directories accounted for 540 of the 1,239 Kotlin files sampled. Indexing those files in their own JVM module resolved 269 more string arguments across 67 files. This change reads Kotlin declarations only.

## What changed

The [module index](../Appsectarium.Core/Languages/Kotlin/KotlinConstants.cs) previously skipped Kotlin files in `src/main/java` and `src/jvmMain/java`. The [regression tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinConstantTests.cs) cover callers and declarations in either directory, a sibling module, conflicting declarations and selecting just the caller. Five cases failed before the change.

| Revision | Exact string arguments | Partial arguments | Exact string initializers | Partial initializers |
|---|---:|---:|---:|---:|
| Before Kotlin rows 2–8, `ba4f9e4` | 6,073 | 0 | 579 | 0 |
| Through helper returns, `2ea61ba` | 6,290 | 572 | 586 | 61 |
| Through data classes, `805d9ca` | 6,290 | 572 | 586 | 61 |
| Both source roots, `kotlin-jvm-source-roots-v14` | 6,559 | 570 | 587 | 61 |

The two samples cover 40,204 argument expressions and 6,539 property initializers. An argument can occur inside an initializer. Count each column separately. Partial results contain known fragments with an unresolved value.

| [Pinned project](kotlin-parity-audit.md#additional-project-snapshots) | Kotlin files | Under Java roots | Arguments | Exact strings before root fix | After | Gain |
|---|---:|---:|---:|---:|---:|---:|
| Tusky | 382 | 382 | 14,455 | 1,458 | 1,642 | 184 |
| Javalin | 165 | 157 | 3,774 | 703 | 788 | 85 |
| Komga | 455 | 0 | 16,983 | 2,618 | 2,618 | 0 |
| KotlinConf app | 50 | 0 | 541 | 119 | 119 | 0 |
| kotlinx.serialization | 16 | 0 | 301 | 56 | 56 | 0 |
| Ktor | 68 | 0 | 1,797 | 731 | 731 | 0 |
| Ktor samples | 103 | 1 | 2,353 | 605 | 605 | 0 |

Of the 269 additional exact strings, 267 were previously unknown and two were partial. They represent 103 distinct values. A separate comparison matched 266 to a single literal value for that constant name in the module. The other three matched the explicitly named owner or the expanded templates. No previously exact string changed under the source root fix. Moving the same files to Kotlin directories in a scratch copy of the inputs reproduced the same argument states, value types and string hashes with `805d9ca`.

Seven initializers became exact between `ba4f9e4` and `805d9ca`. Compiling those isolated expressions and their string dependencies with Kotlin 2.2.21 on JDK 17 confirmed all seven. Six already exact argument strings changed in that interval. All six used Kotlin multi-dollar strings where the earlier result included part of the opening delimiter.

## Cost and limits

| Revision | Bind and evaluate | Including parsing | Managed allocations |
|---|---:|---:|---:|
| `ba4f9e4` | 57.8 ms | 950 ms | 157.9 MB |
| `805d9ca` | 91.6 ms | 926 ms | 179.5 MB |
| Both source roots | 97.3 ms | 971 ms | 194.3 MB |

A temporary .NET 11 Release harness read each project separately, with source bytes already in memory. It parsed the files, bound declarations and top-level functions, then evaluated the last named expression of every valid `value_argument`. A separate pass evaluated the expression after `=` in valid Kotlin property declarations. Comparisons used source path, byte offset and expression kind. The harness recorded state, value type and a hash for strings.

Times cover the argument pass on one worker with tiered compilation disabled. Each revision ran twice in reverse order on the second pass, with one warmup and four timed iterations per process. The table reports medians of eight iterations. The elapsed ranges including parsing overlap. The allocation column counts managed bytes allocated during the pass. It excludes native allocations and does not measure peak memory.

The sample uses the seven archived revisions above and only `.kt` files under `src/{main,jvmMain}/{kotlin,java}`, including build logic in those directories. Other multiplatform layouts are out of scope. These measurements cannot establish a change in end-to-end scan time, candidate volume or AI review effort.

## Data class indexing

At `4533683`, binding eagerly built 356 data class descriptions. The [revised index](../Appsectarium.Core/Languages/Kotlin/KotlinDataClasses.cs) registers 370 distinct candidate names and checks the signature, property declarations and getters on first use. The difference in counts comes from deferring eligibility checks. The module shares the result for each name, including an unsupported declaration. Arguments and copies remain specific to each caller.

Only one candidate needed inspection during the argument pass. The initializer pass needed none. Across the same 40,204 arguments and 6,539 initializers, the two versions produced identical values, fragments, references and definition locations. Two additional controls each declared 250 data classes. One used a single class and the other used all 250. Both versions produced all 500 expected captions. The [parallel caller test](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinArgumentTests.cs) checks that 16 callers can share the same declaration and retain their own values.

| Median per seven-project argument pass | Eager | On demand |
|---|---:|---:|
| Time registering data classes | 5.32 ms | 1.68 ms |
| Managed allocations registering data classes | 5.63 MB | 1.45 MB |
| Managed allocations during binding | 14.59 MB | 10.41 MB |
| Managed allocations including parsing and evaluation | 194.36 MB | 190.19 MB |
| Elapsed time including parsing and evaluation | 990 ms | 1,004 ms |

The follow-up used four processes per version in balanced order, with one warmup and three timed iterations per process. Registration is part of binding. On-demand work after registration counts toward evaluation. The full expression pass allocated 2.1% less managed memory. Its timing ranges overlapped at 911–1,118 ms and 887–1,144 ms.

A separate run reused the parsed documents and rebuilt the module and function indexes on each iteration. Median binding and evaluation time fell from 78.27 to 70.48 ms across 40 timed iterations per version. This isolates the work that changed. Keep the on-demand index for the allocation savings. The timings including parsing show no consistent overall speedup.

## Parsing and Kotlin document setup

The earlier parsing figure combined two operations. The shared parser constructs a syntax tree. Kotlin then collects declarations, imports, local bindings and writes. Splitting those measurements showed that syntax parsing used most of the time while Kotlin setup allocated most of the memory.

| Version | Syntax tree | Kotlin setup | Bind and evaluate | Total | Setup allocations | Total allocations |
|---|---:|---:|---:|---:|---:|---:|
| `02aeafe` | 761 ms | 95 ms | 98 ms | 955 ms | 95.8 MB | 190.2 MB |
| Binary range lookup | 745 ms | 57 ms | 96 ms | 899 ms | 48.5 MB | 142.9 MB |
| Range lookup and direct tree traversal | 748 ms | 40 ms | 72 ms | 861 ms | 21.6 MB | 98.5 MB |

These are independent medians over 12 timed iterations per version. Each version ran in four processes with one warmup and three measured iterations each. The single-worker harness alternated versions and evaluated the same 40,204 arguments. The combined change reduced managed allocations by 48% and median elapsed time by 9.8% in this workload. The baseline and combined time ranges overlapped at 876–1,117 ms and 799–931 ms.

[Kotlin range lookup](../Appsectarium.Core/Languages/Kotlin/KotlinSyntax.cs#L84) uses the existing rows ordered by start byte. Searching backward from the last row at that offset preserves the last named node when several nodes share a range. [Child and ancestor lookups](../Appsectarium.Core/Languages/Kotlin/KotlinSyntax.cs#L110) follow the existing subtree and parent links directly.

The expression timings exclude repeated range lookups. In a separate stress test, looking up all 613,667 distinct named spans once per pass took a median 40.6 ms with binary search and 21.0 ms with the prebuilt dictionary. Those figures exclude dictionary construction. Repeated lookups of the same ranges can favor the dictionary.

Every range lookup across 1,080,388 syntax rows matched the previous implementation. The [range tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinSyntaxTests.cs) cover shared spans, UTF-8 text, empty and incomplete files. All 40,204 argument and 6,539 initializer results matched, including references and definition locations.

The Kotlin setup changes left the shared parser unchanged. In nine separate timed passes through the same files, the parser spent a median 573 ms in `ParseDocument`, 25 ms balancing subtrees, 44 ms building rows and 48 ms resetting state.

## Shared parser follow-up

**Keep the smaller stack reset.** The parser combines child nodes into parents during reductions. A separate instrumented build counted 1,568,961 reduction calls in Kotlin, 333,702 in Java and 3,006,351 in C#. Sampling every 61st call pointed to reductions and lexing as the two largest operations in all three samples. These counts depend on the grammar and inputs.

The parser [reuses stack nodes](../AstGrep/Parsing/Stack/Stack.cs#L125) with space for eight links. Of 7,377,338 resets, 98.8% had one occupied link. Clearing just the occupied slots reduces the number of slots cleared from 59,018,704 to 7,464,026 per pass over the three samples. The parser appends links in order and only resets the count after clearing them. All eight slots were occupied on nine resets in the C# sample.

| Language | Files | Syntax rows | Files with parse errors, both builds | Median paired time change | Faster pairs |
|---|---:|---:|---:|---:|---:|
| Kotlin | 1,239 | 1,080,388 | 13 | −0.05% | 4/8 |
| Java | 600 | 397,249 | 0 | −1.41% | 5/8 |
| C# | 495 | 1,554,800 | 17 | −2.37% | 7/8 |

The baseline was `252d5d3`. Kotlin used the seven projects above. Java used the first 600 tracked Java files under `src/main/java` in bytewise path order from Fineract `417d1835`. C# used all tracked C# files in `Appsectarium.Core` at the baseline. SHA-256 hashes of the complete ordered syntax rows matched for each language. The [parser reuse tests](../tests/AstGrep.Tests/ManagedSyntaxTests.cs) also compare valid input before and after malformed input.

The comparison used .NET 11 Release, one worker, tiered compilation disabled and preloaded source bytes. Two isolated builds alternated first position on batches of 32 files. The table reports the median percentage change for eight paired passes after one warmup. C# showed the clearest small improvement. Kotlin was flat and the Java result varied. These are parser timings only.

A separate experiment skipped zero-length array copies when removing a stack version. Although those calls were frequent in sampled stacks, the untraced medians showed no improvement in any language. The array code stays unchanged.

## Where to spend the next test cycle

- All 47 explicit Spring `@Qualifier` uses found with a direct import were literal strings in Komga, which had no Java sources in the sampled roots. Tusky and Javalin do use Java declarations. A project combining a Java constant, Kotlin qualifier and competing beans would be a better test of row 9.
- Data class support changed no measured argument or initializer state, value type or string hash between `2ea61ba` and `805d9ca`. Keep the [focused tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinDataClassTests.cs) and look for a workload that exercises data class reads before expanding support.
