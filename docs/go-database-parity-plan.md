# Go database candidate quality plan

[Implementation and pinned-app comparison](go-database-validation.md)

## Goal and evidence

Improve Go database review questions by proving when query *structure* is fixed, showing where separately bound *values* enter, and keeping dynamic structure reviewable. C# is the north star for proof quality and review admission, while Java's Fineract result is the measured example of reduced fixed-query questions. This is selective semantic parity, not a port of C# syntax or a target of equal candidate counts.

This plan is based on the current Go scanner in [`GoDatabase.cs`](../Appsectarium.Core/Languages/Go/GoDatabase.cs), [`GoOrm.cs`](../Appsectarium.Core/Languages/Go/GoOrm.cs), [`GoPaths.cs`](../Appsectarium.Core/Languages/Go/GoPaths.cs), and the shared [review admission](../Appsectarium.Core/Languages/Dotnet/Review/ReviewDotnetAdmission.cs). The C# reference is its [fixed SQL evaluator](../Appsectarium.Core/Languages/Dotnet/CsharpFixedSql.cs) and database binding and ORM passes. The earlier Java [fixed-query work](../MIGRATION.md#java) removed 129 deferred Fineract reviews with exact fixed SQL proofs on a pinned application. Those numbers are evidence for that Java workload, not a forecast for Go.

The existing [Go port measurements](../MIGRATION.md#go-cross-file-sql-receiver-resolution) show why raw coverage is insufficient as a success metric. On Miniflux, cross-file receiver resolution recovered 123 SQL sites and added 112 fixed SQL proofs while Comprehensive SQL reviews rose from 2 to 18. On Gogs, expanded GORM/XORM binding also increased observations and reviews. Neither result alone proves better questions. Before changing Go, remeasure its current Fast, Standard, and Full native inventories on the pinned Miniflux 2.2.7 (`f99dff5`) and Gogs 0.13.4 (`d958a47`) sources, and classify the database groups and sample bundles. Use the same pinned sources for every comparison.

## Baseline Go coverage and useful parity

| Area | Go at baseline | C# or Java lesson | Go decision |
| --- | --- | --- | --- |
| SQL receivers and parameters | Recognizes typed `database/sql`, `pgx`, `sqlx`, prepared statements, GORM and XORM; captures SQL and bound values separately. | C# ties proof to the exact sink operand and keeps parameter evidence. | Retain the receiver gates. Verify execution-boundary argument positions and binding facts per API before closing questions. |
| Fixed SQL text | Proves literals, stable local initializers, concatenation, fixed `fmt.Sprintf` arguments and a unique zero-argument helper. Proof is attached to the sink's exact `query` capture. | C# checks writes, scope, all fixed branch results and bounded helpers; Java follows stable declarations and records their locations. | Add only common, source-visible Go forms that leave actual database questions open. Preserve declaration locations and reject ambiguous or mutable sources. |
| Structured ORM conditions | GORM/XORM mark a filter structured when its *type* is a map or struct. Review admission closes `query-role:structured-filter` sinks. | A structured API is safe from query-text injection only when its structure is controlled. | Check the construction and keys, not the type alone. Separate dynamic identifiers from ordinary bound values. |
| MongoDB filters | Typed collection methods record a CWE-943 sensitive operation and the whole filter; request JSON into `bson.M` is observed separately. | A reviewer needs to distinguish fixed field/operator names from caller-controlled document shape. | Classify a bounded set of `bson.M`/`bson.D` literals and local aliases; keep raw or request-created document structure open. |
| Review output | Fixed SQL proof can close an exact SQL question; dynamic query facts identify a local producer. | Fineract showed that removed IDs and improved grouping matter only when the underlying proof and question are right. | Compare exact IDs, groups, bundles, and source locations; review a sample of every changed cohort. |

## Ordered implementation

| Order | Expected candidate value | Relative cost | Gate before expansion |
| --- | --- | --- | --- |
| 0. Current inventory | Identifies the questions worth improving | Small | Source-check a sample of each cohort. |
| 1. ORM structure proof | Prevents incorrect closure and makes filter questions precise | Medium | Dynamic-key negatives remain admitted. |
| 2. Fixed SQL and bindings | Can close fixed-query questions as in Java | Medium | A real app has unresolved fixed-query questions. |
| 3. ORM identifier choices | Explains common dynamic order/column/table questions | Small to medium | The baseline has these candidate groups. |
| 4. Mongo filter shape | Improves NoSQL questions with source facts | Medium | The baseline has enough typed Mongo candidates. |

### 0. Measure and choose the first cohorts

Export complete review inventories and database implementation groups for Miniflux and Gogs on the current scanner, including all marker pages. Tabulate SQL versus ORM versus Mongo, fixed versus dynamic query, bound values, group size, and question text for a small source-checked sample. Record the most common *unresolved* patterns. Use a synthetic Go repository to isolate each proposed behavior. This baseline decides whether rows 2–4 have enough real candidates to warrant their cost; row 1 is a correctness fix regardless.

### 1. Make ORM structure closure sound (first code change)

Replace the type-only `StructuredCondition` closure for GORM and XORM with a bounded structural proof. Admit a fixed-key struct selector or `map[string]any` literal only when the chosen field names and operators are source-visible and fixed at the call; follow a stable local initializer if it has no subsequent mutation or escape. Unknown map construction, assignments to map keys, receiver-controlled fields, an unbound helper, and unresolved aliases remain reviewable. Carry a source location for the filter construction into the evidence. Test GORM `Where`/`Or`/`Not` and supported XORM condition calls separately; do not apply the proof to `Raw`, `Exec`, `Order`, `Table`, `Select`, or join SQL text. Keep resource access and authorization questions even when filter syntax is fixed.

**Acceptance:** an exact structured filter closes its SQL-structure question; a request-selected key or mutated map stays in the review inventory and its bundle names the key producer. A bound request value in a fixed field does not turn into a SQL-text path. Ambiguous receivers and types do not acquire proofs.

### 2. Improve fixed SQL text and binding evidence at execution sites

For `database/sql`, `pgx`, `sqlx`, GORM raw SQL, and XORM SQL, trace a unique package `const` or stable local declaration across files in the same Go package; support fixed alternatives only when every branch result is fixed. Record the producer declaration(s), query expression, API, and value argument locations. Keep the evaluator bounded and cache source indexes per scan. Do not evaluate general helpers, builders, environment/config values, reflection, or arbitrary formatting. A `fmt.Sprintf` query remains open if any substitution can change SQL tokens. Recheck prepared statement aliases and `sqlx` named arguments at their execution boundary; only call a value bound when the recognized API actually binds it. Fixed query proof must close only the matching SQL-text question, never an independent authorization or database permissions question.

**Acceptance:** stable constant plus separately bound input yields a fixed SQL proof and a protected value path; an input interpolated into the query, an unstable local, or an ambiguous package declaration remains reviewable. The inventory audit cites the exact query operand and producer. Add one focused case for each API family actually changed.

### 3. Distinguish ORM identifier choices from data values

Inspect GORM `Order`, `Table`, `Select`, `Group`, `Having`, `Joins` and XORM equivalents by argument role. Literal or package-constant identifiers and a bounded application-owned allowlist can close a query-structure question; a caller-controlled column/table/order string remains open even if its values are bound elsewhere. Do not infer safety from a placeholder in an identifier position. Capture the source choice and the final ORM call together so related review IDs can group by implementation. Start with the methods represented in the baseline groups, then add other methods only when a source example needs them.

**Acceptance:** a fixed allowlist choice and a request-provided order string produce different inventories and clear reasons. A query constructed with a dynamic SQL fragment remains open despite separate value binding.

### 4. Add bounded Mongo filter structure facts if the baseline warrants it

For the typed MongoDB collection calls already recognized, distinguish fixed field/operator keys with variable scalar values from caller-controlled keys, nested operator documents, raw document bytes/JSON, and request-decoded maps. Begin with literal `bson.M`/`bson.D` and one stable local; follow only source-visible nested literals. Preserve the filter producer and execution site. Do not close a CWE-943 question solely because the input has a BSON type or a fixed top-level field. Keep `$where` or any executable predicate and request-controlled document shape explicitly reviewable. Add no general BSON evaluator until the changed question cohort demonstrates a need.

**Acceptance:** the review bundle identifies the specific dynamic field/operator or raw document origin. A fixed-shape filter with user values is described as such, without claiming authorization or tenant isolation is proved. Compare the actual Mongo candidate cohort before considering admission changes.

## Validation and stopping rule

1. For each row, use a small synthetic Go repository with positive, negative and ambiguity cases. Assert evidence **and** inventory disposition, Fast/Standard/Full queue membership, and the rendered source facts. Include a same-named local API, reassignment or escape, cross-file ambiguity, and a fixed query with user values. Keep unrelated resource and authorization questions visible.
2. Compare the same pinned Miniflux and Gogs source trees before/after with complete inventories and group by implementation. Report added, removed and changed IDs by SQL/ORM/Mongo cohort, plus group counts and inspected example bundles. Sample removed questions against source to verify the claimed proof; sample surviving dynamic questions to verify the reviewer gets the needed origin. Do not count an evidence increase or a moved effort tier as a false-positive reduction. Repeat on a third Go application only if the first two lack a relevant cohort.
3. Run at least three paired fresh-process scan and inventory timings with identical sources, worker count, build and effort, alternating order. Record medians and the largest per-pair increase. Any increase **over 1,000 ms** needs a repeat and an implementation or scope recheck if it recurs. Stop expanding a row when it does not improve a real candidate/question cohort or costs disproportionate runtime.

The deliverable for each row is a short before/after table, source-checked examples, focused tests and timing samples. There is no Go parity percentage target. The strongest success is fewer demonstrably fixed-query questions, clearer dynamic-query questions, and no lost unsafe or authorization candidates.

## Implementation status

Rows 1–4 now cover the source-visible forms that changed the pinned Go cohorts: exact GORM/XORM map and struct keys, nested GORM conditions, XORM builder expression trees, stable SQL constants and writes, fixed ORM identifier choices, a verified source-owned SQL formatter, bounded clause-slice builders, and fixed MongoDB filter and update documents. Dynamic SQL evidence includes local fragment method definitions without closing the question. Monstache supplied the typed Mongo cohort missing from the first two apps. The [validation](go-database-validation.md) records forty removed database questions, four newly detected dynamic Mongo operations, and the final timing gate.

The remaining Miniflux builders include caller-selected sorting clauses, and Gogs' remaining order, schema-derived table, and test database identifiers lack a fixed-choice proof. Monstache retains its variable selector and script-provided queries, pipeline, and bulk models. These stay as explicit questions with operation-specific source context. Closing them from a builder or BSON type name would lose valid questions; any future closure needs a source-visible allowlist or complete model and caller proof.
