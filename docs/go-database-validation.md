# Go database candidate comparison

This comparison uses Appsectarium `origin/main` at `01e0085ddf89525832dae80f87e2c872e289d6d55e01508fbcf18d5d9ab496ef` and the Go database changes in this branch. Both scanners used the same pinned sources, complete review inventories, Release builds and the same local SDK. Fast, Standard and Full below count initial native IDs; Full's later review work is outside this comparison.

| Application | Source revision | Scanned files | Database IDs, main → changed | Database implementation groups | All Standard IDs |
| --- | --- | ---: | ---: | ---: | ---: |
| Miniflux 2.2.7 | `f99dff5238484c5f22b204c464239bec716976f5` | 322 | 18 → 12 | 15 → 12 | 146 → 140 |
| Gogs 0.13.4 | `d958a47a0e9d8747e399c687fdb3ec64a3b1a736` | 353 | 39 → 30 | 27 → 22 | 170 → 161 |

Fast IDs did not change (Miniflux 105, Gogs 124). Standard and Full each removed six Miniflux and nine Gogs IDs with no added IDs. Coverage and parse failures matched: Miniflux 322 scanned with zero failures; Gogs 353 scanned with zero failures. The six removed Miniflux questions have fixed SQL proof at the exact query operand. Source inspection found fixed branch appends in `internal/storage/category.go:148`, fixed query replacements in `category.go:247,268,275`, and fixed replacements in `internal/storage/entry.go:575,585`. These are bounded source checks, not a claim that every remaining database question is a finding.

The nine removed Gogs questions call `dbutil.Quote` with a fixed format and a fixed `"user"` identifier at `internal/db/orgs.go:67`, `repo.go:1145`, and `users.go:783,786,827,882,902` (some lines contain more than one call). Each proof cites the helper in `internal/dbutil/string.go:15`. The new evaluator verifies the helper's complete source body: a local slice sized to the variadic strings, a loop assigning every element from that string with optional fixed quote characters, and a final `fmt.Sprintf` using the caller's fixed format. A synthetic test proves the same structure under unrelated names and keeps a variant with a runtime table value reviewable. Gogs' remaining questions include ORM query-builder objects, request-selectable order strings, and backup SQL identifiers derived from schema names. The pinned applications have no typed MongoDB filter question cohort, so Mongo admission was not changed.

A synthetic GORM review bundle checks the question text as well as admission. For `Order(r.FormValue("order"))`, the traced path now asks whether an application-owned allowlist constrains the order clause instead of asking whether the value was parameterized. For a map keyed by `r.FormValue("field")`, the observation asks who controls the filter field or operator key. Both questions keep the exact operand and source location. The Go path question for a traced Mongo filter now distinguishes document keys/operators from values rather than assuming every filter uses `$where`.

On Gogs, the surviving `internal/db/repos.go:217` `Order(orderBy)` bundle asks whether `orderBy` selects an ORM table, column, grouping or order clause from an application-owned allowlist. Its review ID remains unchanged.

Three paired fresh-process inventory runs per application followed a warmup, alternating main and changed scanner order with five workers. `worst_delta_ms` is the largest changed-minus-main paired increase, including runs where the median improved.

| Application | Main median | Changed median | Worst increase | One-second gate |
| --- | ---: | ---: | ---: | --- |
| Miniflux | 2,963 ms | 3,006 ms | +156 ms | Pass |
| Gogs | 5,901 ms | 6,397 ms | +868 ms | Pass |

All 649 Appsectarium tests pass, including Go positive and negative cases for fixed SQL writes, cross-file constants, ORM maps and structs, dynamic keys, order choices, and the source-owned formatter. The focused cases check inventory admission as well as evidence. The measured candidate benefit is six source-checked Miniflux and nine source-checked Gogs question removals.
