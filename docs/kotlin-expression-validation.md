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

## Where to spend the next test cycle

- All 47 explicit Spring `@Qualifier` uses found with a direct import were literal strings in Komga, which had no Java sources in the sampled roots. Tusky and Javalin do use Java declarations. A project combining a Java constant, Kotlin qualifier and competing beans would be a better test of row 9.
- Data class support changed no measured argument or initializer state, value type or string hash between `2ea61ba` and `805d9ca`. The [focused tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinDataClassTests.cs) establish the semantics. Measure the cost of indexing unused data classes before extending this feature.
