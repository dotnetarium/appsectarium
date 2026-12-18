# Go database candidate comparison

This comparison uses Appsectarium `origin/main` at `01e0085ddf89525832dae80f87e2c872e289d6d55e01508fbcf18d5d9ab496ef` and the Go database changes in this branch. Both scanners used the same pinned sources, complete review inventories, Release builds and the same local SDK. Fast, Standard and Full below count initial native IDs; Full's later review work is outside this comparison.

| Application | Source revision | Scanned files | Database IDs, main → changed | Database implementation groups | All Standard IDs |
| --- | --- | ---: | ---: | ---: | ---: |
| Miniflux 2.2.7 | `f99dff5238484c5f22b204c464239bec716976f5` | 322 | 18 → 9 | 15 → 9 | 146 → 138 |
| Gogs 0.13.4 | `d958a47a0e9d8747e399c687fdb3ec64a3b1a736` | 353 | 39 → 23 | 27 → 17 | 170 → 154 |
| Monstache | `84cb7f2de4af6541bbc07552c7b96b5dae267e6f` | 4 | 16 → 5 | 14 → 3 | 26 → 15 |

Standard and Full each removed nine Miniflux, sixteen Gogs, and fifteen Monstache database IDs. Monstache also gained four Mongo IDs from newly recognized operations and source-owned collection return types. Miniflux gained one outbound HTTP ID from a source-owned `*http.Client` return type; its Fast count is 105 → 106, while Gogs Fast remains 124. Monstache Fast is 26 → 15 because its native Mongo questions participate in Fast. Coverage and parse failures matched on each pinned source. The first six Miniflux removals have fixed SQL proof at the exact query operand: fixed branch appends in `internal/storage/category.go:148`, fixed query replacements in `category.go:247,268,275`, and fixed replacements in `internal/storage/entry.go:575,585`.

Nine removed Gogs questions call `dbutil.Quote` with a fixed format and a fixed `"user"` identifier at `internal/db/orgs.go:67`, `repo.go:1145`, and `users.go:783,786,827,882,902` (some lines contain more than one call). Each proof cites the helper in `internal/dbutil/string.go:15`. The evaluator verifies the helper's complete source body: a local slice sized to the variadic strings, a loop assigning every element from that string with optional fixed quote characters, and a final `fmt.Sprintf` using the caller's fixed format. A synthetic test proves the same structure under unrelated names and keeps a variant with a runtime table value reviewable.

The next seven removed Gogs questions are fixed, source-visible ORM condition objects: nested GORM `Where`/`Or` chains in `internal/db/actions.go:105,144` and `users.go:783`, and XORM `builder.Or`/`And`/`Expr`/`In` trees in `org.go:509,519,552`. The proof requires the actual ORM receiver or imported builder API, fixed SQL text and identifier slots, and scalar bound arguments. Synthetic negative cases keep request-selected SQL and column names and a dynamic `gorm.Expr` reviewable. The fixed condition proof does not prove authorization.

Three further Miniflux removals are source-checked builder fragments at `internal/storage/batch.go:73`, `entry_query_builder.go:231`, and `feed_query_builder.go:310`. The proof checks every same-package use of the private `[]string` clause field, fixed literal or integer-only `fmt.Sprintf` appends, joins, constructor values, and the exact SQL write at execution. It refuses aliases, escapes, dynamic appends, and caller-selected sort fragments. Synthetic tests include a cross-file mutation and a type alias that could hide a write. The remaining `GetEntries`, `GetEntryIDs`, `GetFeeds`, and pagination questions include dynamic sorting, so their SQL questions stay open. Gogs' surviving questions include request-selectable order strings and backup SQL identifiers derived from schema names.

Monstache provided a real MongoDB cohort. Fifteen fixed-shape `bson.M` filter or update questions closed after checking every key and nested scalar value, including stable local maps and a named `[]string` type without a BSON marshaler. `UpdateOne` closure requires both the filter and update document to be fixed. The remaining `processRelated` selector at `monstache.go:1299` uses a variable field name or a source-owned selector builder. Four newly detected questions cover `BulkWrite` models at `1705`, a script-provided `Aggregate` pipeline at `3940`, and script-provided `Find`/`FindOne` queries at `3955,3977`. Their rendered questions ask about the actual model, pipeline, field, or filter producer. A synthetic suite checks `bson.M`/`bson.D`, nested operators, replacements, `Distinct`, dynamic keys, request-decoded maps, custom BSON marshalers, and a collection returned by a source-owned method. Fixed BSON shape does not prove authorization.

A synthetic GORM review bundle checks the question text as well as admission. For `Order(r.FormValue("order"))`, the traced path now asks whether an application-owned allowlist constrains the order clause instead of asking whether the value was parameterized. For a map keyed by `r.FormValue("field")`, the observation asks who controls the filter field or operator key. Both questions keep the exact operand and source location. The Go path question for a traced Mongo filter now distinguishes document keys/operators from values rather than assuming every filter uses `$where`.

On Gogs, the surviving `internal/db/repos.go:217` `Order(orderBy)` bundle asks whether `orderBy` selects an ORM table, column, grouping or order clause from an application-owned allowlist. Its review ID remains unchanged.

Three paired fresh-process inventory runs per application followed a warmup, alternating main and changed scanner order with the same default worker configuration. `worst_delta_ms` is the largest changed-minus-main paired increase, including runs where the median improved.

| Application | Main median | Changed median | Worst increase | One-second gate |
| --- | ---: | ---: | ---: | --- |
| Miniflux | 2,077 ms | 2,229 ms | +207 ms | Pass |
| Gogs | 5,435 ms | 5,475 ms | +616 ms | Pass |
| Monstache | 1,092 ms | 1,083 ms | +16 ms | Pass |

The earlier Gogs timing set had one +1,448 ms pair; an isolated three-pair repeat and this final three-pair set stayed under the one-second gate. Final timings use the same Release binaries, pinned sources, default worker configuration, and alternating run order.

All 657 Appsectarium tests pass. Focused cases check evidence, inventory admission, fixed versus dynamic document shape, and the source context of removed and surviving questions. The three pinned apps have forty source-checked database question removals and four new Mongo questions with dynamic structure. Miniflux also has one new outbound HTTP question from the recovered client receiver.
