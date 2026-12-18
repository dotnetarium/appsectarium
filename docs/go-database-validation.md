# Go database candidate comparison

This comparison uses Appsectarium `origin/main` at `01e0085ddf89525832dae80f87e2c872e289d6d55e01508fbcf18d5d9ab496ef` and the Go database changes in this branch. Both scanners used the same pinned sources, complete review inventories, Release builds and the same local SDK. Fast, Standard and Full below count initial native IDs; Full's later review work is outside this comparison.

| Application | Source revision | Scanned files | Database IDs, main → changed | Database implementation groups | All Standard IDs |
| --- | --- | ---: | ---: | ---: | ---: |
| Miniflux 2.2.7 | `f99dff5238484c5f22b204c464239bec716976f5` | 322 | 18 → 12 | 15 → 12 | 146 → 140 |
| Gogs 0.13.4 | `d958a47a0e9d8747e399c687fdb3ec64a3b1a736` | 353 | 39 → 23 | 27 → 17 | 170 → 154 |

Fast IDs did not change (Miniflux 105, Gogs 124). Standard and Full each removed six Miniflux and sixteen Gogs IDs with no added IDs. Coverage and parse failures matched: Miniflux 322 scanned with zero failures; Gogs 353 scanned with zero failures. The six removed Miniflux questions have fixed SQL proof at the exact query operand. Source inspection found fixed branch appends in `internal/storage/category.go:148`, fixed query replacements in `category.go:247,268,275`, and fixed replacements in `internal/storage/entry.go:575,585`. These are bounded source checks, not a claim that every remaining database question is a finding.

Nine removed Gogs questions call `dbutil.Quote` with a fixed format and a fixed `"user"` identifier at `internal/db/orgs.go:67`, `repo.go:1145`, and `users.go:783,786,827,882,902` (some lines contain more than one call). Each proof cites the helper in `internal/dbutil/string.go:15`. The evaluator verifies the helper's complete source body: a local slice sized to the variadic strings, a loop assigning every element from that string with optional fixed quote characters, and a final `fmt.Sprintf` using the caller's fixed format. A synthetic test proves the same structure under unrelated names and keeps a variant with a runtime table value reviewable.

The next seven removed Gogs questions are fixed, source-visible ORM condition objects: nested GORM `Where`/`Or` chains in `internal/db/actions.go:105,144` and `users.go:783`, and XORM `builder.Or`/`And`/`Expr`/`In` trees in `org.go:509,519,552`. The proof requires the actual ORM receiver or imported builder API, fixed SQL text and identifier slots, and scalar bound arguments. Synthetic negative cases keep request-selected SQL and column names and a dynamic `gorm.Expr` reviewable. The fixed condition proof does not prove authorization.

Miniflux's remaining dynamic SQL builders assemble clause slices through many receiver methods. A fixed query claim would require checking every write and every caller of those mutable slices. The scanner now includes the local fragment-producing method body in the review facts for `entry_query_builder.go:231`; its ID remains open. Gogs' surviving questions include request-selectable order strings and backup SQL identifiers derived from schema names. The pinned applications have no typed MongoDB filter question cohort, so Mongo admission was not changed.

A synthetic GORM review bundle checks the question text as well as admission. For `Order(r.FormValue("order"))`, the traced path now asks whether an application-owned allowlist constrains the order clause instead of asking whether the value was parameterized. For a map keyed by `r.FormValue("field")`, the observation asks who controls the filter field or operator key. Both questions keep the exact operand and source location. The Go path question for a traced Mongo filter now distinguishes document keys/operators from values rather than assuming every filter uses `$where`.

On Gogs, the surviving `internal/db/repos.go:217` `Order(orderBy)` bundle asks whether `orderBy` selects an ORM table, column, grouping or order clause from an application-owned allowlist. Its review ID remains unchanged.

Three paired fresh-process inventory runs per application followed a warmup, alternating main and changed scanner order with the same default worker configuration. `worst_delta_ms` is the largest changed-minus-main paired increase, including runs where the median improved.

| Application | Main median | Changed median | Worst increase | One-second gate |
| --- | ---: | ---: | ---: | --- |
| Miniflux | 2,637 ms | 2,341 ms | +417 ms | Pass |
| Gogs repeat | 6,192 ms | 5,940 ms | +591 ms | Pass on recheck |

The first final Gogs timing set had one +1,448 ms pair, with +863 ms and +139 ms on its other pairs. An isolated three-pair repeat had -252 ms, +591 ms, and -650 ms; the over-one-second increase did not recur. Both measurements used the same Release binaries and pinned source.

All 651 Appsectarium tests pass, including Go positive and negative cases for fixed SQL writes, cross-file constants, ORM maps and structs, nested GORM conditions, XORM builder trees, dynamic keys, order choices, and the source-owned formatter. Focused cases check inventory admission as well as evidence. The measured candidate benefit is six source-checked Miniflux and sixteen source-checked Gogs question removals. Miniflux has one changed review fact with no ID or effort movement.
