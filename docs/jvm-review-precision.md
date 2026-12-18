# Java and Kotlin language understanding

**Start with exact strings and declaration identity, then use those facts to explain Spring wiring.** A formatter named by a constant is a useful first example. It exercises string evaluation, scope and registration lookup without requiring an application. The wider backlog covers calls, objects, control flow, project boundaries and framework context.

This plan uses [main at 01e0085d](https://github.com/dotnetarium/appsectarium/tree/01e0085ddf89525832dae80f87e2c872e289d6d55e01508fbcf18d5d9ab496ef) as its baseline. The [optional JVM tests](../tests/README.md#optional-jvm-reference-tests) verify compiler and Spring runtime behavior independently of Appsectarium. The Java changes below began with the Spring Data query proof from the Fineract review. See [Kotlin status and remaining work](#kotlin-status-and-remaining-work) for the corresponding Kotlin plan.

## Implemented Spring Data query proof

Appsectarium closes the SQL-text review at a Spring Data `@Query` declaration when it can resolve the fixed query and match every named placeholder to a unique explicit `@Param`. Fixed parameterless queries can also qualify. The original operation, resolved text, and binding locations stay in evidence, and the inventory audit records the closure. Positional parameters, additional query or rewriter options, template expressions, and unresolved values stay reviewable. [Scanner implementation](../Appsectarium.Core/Languages/Java/JavaRepositoryDeclarations.cs) · [Inventory regression test](../tests/Appsectarium.Tests/Languages/Java/JavaFixedSqlTests.cs)

## Implemented fixed SQL builder lookup

The Java SQL evaluator checks source-visible base types for member declarations that could shadow `StringBuilder` or `StringBuffer`. A missing or ambiguous base keeps the proof open. A mapper reference typed as a final class can select that class’s helper even when the reference is reassigned. The helper still has to prove its return value from fixed expressions. [Fixed SQL evaluator](../Appsectarium.Core/Languages/Java/JavaFixedSql.cs) · [Regression tests](../tests/Appsectarium.Tests/Languages/Java/JavaFixedSqlTests.cs)

## Implemented fixed SQL constants

The Java SQL evaluator follows simple type-qualified references and explicit static imports to source-visible static final string declarations. It checks for shadowing and resolves literal and concatenated initializers. The proof records the declaring source location and exact string value. Missing or ambiguous types, receiver values, and runtime initializers keep the query review open. [Constant resolver](../Appsectarium.Core/Languages/Java/JavaSqlConstants.cs) · [Regression tests](../tests/Appsectarium.Tests/Languages/Java/JavaFixedSqlTests.cs)

## Implemented fixed SQL choices through local assignments

An initialized local Java string can contribute to the fixed SQL proof when its initializer and every replacement value are fixed. Appends qualify when the appended text is fixed and the append cannot repeat during the local variable's lifetime. The proof keeps the initializer, writes, and source constant declarations in evidence. Runtime values and potentially repeated appends keep the review open. [Fixed SQL evaluator](../Appsectarium.Core/Languages/Java/JavaFixedSql.cs) · [Regression tests](../tests/Appsectarium.Tests/Languages/Java/JavaFixedSqlTests.cs)

## Implemented Jackson tree-read proof

The Java scanner records a tree-read proof for `ObjectMapper.readTree(String)` when it can trace the receiver to a default mapper whose source-visible uses stay within text tree reads and permitted JSON syntax configuration. The inventory retains the original payload evidence and records why the object-deserialization review closed. The proof cites the mapper allocation and any observed setting for unescaped control characters. Calls through supplied mappers, custom modules, exposed mappers, caller-supplied parsers, and `readValue` stay reviewable. [Jackson scanner](../Appsectarium.Core/Languages/Java/JavaJackson.cs) · [Regression tests](../tests/Appsectarium.Tests/Languages/Java/JavaProvenanceTests.cs)

## Implemented command permission tracing

Appsectarium traces direct JAX-RS mutation returns through a source-visible Spring service and a fresh command builder. It derives the permission from the builder's values and the constructed object's getter. It binds the source guard when the called check rejects the permission through a security exception or an exception mapped to HTTP 403. The implementation view groups routes by the shared guard and retains each route's review ID, permission, and any path parameters forwarded into the command. Effective Spring binding, alternate authorization branches, and caller authority over each resource remain review checks. [Command analyzer](../Appsectarium.Core/Languages/Java/JavaCommandAuthorization.cs) · [Inventory regression](../tests/Appsectarium.Tests/Languages/Java/JavaCommandAuthorizationTests.cs)

Run from the Fineract worktree root to include `fineract-core` as source context and limit review anchors to `fineract-provider`.

```sh
provider_files=$(mktemp)
git ls-files 'fineract-provider/**/*.java' > "$provider_files"
appsectarium investigate review-inventory . --files-from "$provider_files" --diff-mode full --all-marker-pages true --output provider-review
appsectarium investigate review-inventory-list --inventory provider-review --capability authorization --selection comprehensive --group-by implementation
```

## Implemented Spring MVC authorization context

Appsectarium attaches literal `hasAuthority` and `hasAnyAuthority` policies from `@PreAuthorize` to mutation reviews. The implementation view groups routes with the same authority set and candidate method-security configuration. Each group retains individual review IDs and source locations. Spring profiles and conditional registrations remain visible, and each route still requires a decision about effective configuration and caller authority. [Spring policy analysis](../Appsectarium.Core/Languages/Java/JavaSpringAuthorization.cs)

The scanner also follows an entity returned by an inherited helper into a typed mutation call. It can follow a source-visible lookup method reference, recognize branches controlled by the requested operation, and cite the predicate and rejecting statement. Reassigned objects, incompatible operations, ambiguous declarations, and catches that return a fallback can leave the handoff unresolved. [Resource analysis](../Appsectarium.Core/Languages/Java/JavaSpringResourceGuards.cs) · [Inventory regressions](../tests/Appsectarium.Tests/Languages/Java/JavaSpringAuthorizationTests.cs)

## Kotlin status and remaining work

**Kotlin rows 2–8 are implemented within the limits below.** The [seven-project expression comparison](kotlin-expression-validation.md) supports indexing Kotlin files in Java source directories. Defer row 9 until a mixed-language application exercises the proposed qualifier lookup. The [Kotlin port audit](kotlin-parity-audit.md#caller-context-spring-writes-and-nio-channels) records earlier framework and project comparisons.

### Implemented Kotlin string expressions

[Literal](../Appsectarium.Core/Languages/Kotlin/KotlinLiterals.cs) evaluates concatenation and simple templates using [visible constants and stable locals](../Appsectarium.Core/Languages/Kotlin/KotlinSyntax.cs#L180). It records referenced names and the source positions of resolved string declarations, including a unique companion constant. A missing substitution leaves any known [fragments](../Appsectarium.Core/Scanning/LiteralFact.cs#L21) available. [FixedText](../Appsectarium.Core/Languages/Kotlin/KotlinEvidence.cs#L158) can also recognize literal alternatives without choosing one value.

The [source tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinLiteralTests.cs) use `const val STYLE = "plain"` and a function parameter `suffix: String`.

| Kotlin expression | Expected result |
|---|---|
| `"card-" + STYLE`, `"card-$STYLE"`, `"card-${STYLE}"` | All yield `card-plain` and identify the same constant. |
| `"card-${STYLE}!"` after a local `val STYLE = "local"` | Yield `card-local!` and identify the local declaration. |
| `"card-\$STYLE"` and `"""card-$STYLE"""` | The escaped dollar produces literal `card-$STYLE`. The raw string still interpolates to `card-plain`. |
| `"card-" + suffix` and `"card-$suffix"` | Preserve the known prefix `card-` and the unresolved reference. Leave the complete text unknown. |

Evaluation is bounded by nesting depth, expression visits and the size of expanded literals. Numeric arithmetic and arbitrary calls remain unresolved. In a raw string such as `"""\$STYLE"""`, Kotlin keeps the backslash and interpolates the name. When the parser reports both as plain content, the evaluator leaves the value unknown. The [compiler test](../tests/jvm-reference/src/test/kotlin/cards/KotlinValuesTest.kt) records the runtime result.

### Implemented Kotlin branches and writes

[Conditional evaluation](../Appsectarium.Core/Languages/Kotlin/KotlinLiterals.cs#L134) selects the branch of an `if` when the Boolean condition is known. With an unknown condition, two equal literal results give one value. For `if (flag) "red" else "blue"`, the value remains unknown and each color has a separate source location. Neither color is a fragment common to both results. Branches may be direct expressions or single-expression blocks.

[Local reads](../Appsectarium.Core/Languages/Kotlin/KotlinSyntax.cs#L205) use the initializer at the point of the read. In `var title = "A"; val copy = title; title = "B"`, `copy` still resolves to `"A"`. Later reads of `title` remain unknown because the evaluator stops at a possible write. It checks the declaration behind the name, nested writes and writes that can carry over to the next loop iteration.

[Reachability](../Appsectarium.Core/Languages/Kotlin/KotlinEvidence.cs#L135) treats a direct `return@forEach` as an exit from the current callback. Execution can continue after the call. The [source tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinLiteralTests.cs) and [JVM reference cases](../tests/jvm-reference/src/test/kotlin/cards/KotlinValuesTest.kt) cover the examples.

### Implemented Kotlin constant lookup across files

The [constant index](../Appsectarium.Core/Languages/Kotlin/KotlinConstants.cs) groups discovered Kotlin files by module before file selection. Both `java` and `kotlin` directories under `src/main` and `src/jvmMain` can contain `.kt` declarations. It includes top-level `const val` declarations and constants in top-level objects and class companions. [Lexical lookup](../Appsectarium.Core/Languages/Kotlin/KotlinSyntax.cs#L159) keeps local declarations and parameters in scope. The evaluator follows explicit imports, aliases, same-package names and qualified names. It evaluates each initializer with the declaring file's imports and records the source location of each resolved string declaration.

For example, given `import alternate.Labels as Other`, `Other.CARD` selects the constant in `alternate.Labels`, while `Labels.CARD` can still use the caller's package. The [source tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinConstantTests.cs) compare both project and selected-file results. Removing the supporting file leaves the reference unresolved even if other modules declare the same name.

The [JVM source-root convention](../Appsectarium.Core/Languages/Kotlin/KotlinKtorConfiguration.cs#L36) groups `src/main/kotlin` and `src/jvmMain/kotlin` under the same project prefix and accepts repository-root Kotlin files. Private declarations stay in their file. Conflicting aliases, duplicate owners and duplicate constants remain unresolved. The index does not infer dependencies between modules, follow wildcard imports or load Java constants.

### Implemented Kotlin Spring constructor qualifiers

The [Spring registration index](../Appsectarium.Core/Languages/Kotlin/KotlinSpringBeans.cs#L24) reads factory methods on top-level `@Configuration` classes in the same module. A bare `@Bean` uses the method name. An explicit name list such as `@Bean(name = [CARD, "simple"])` replaces the method name. The constant and alias can identify the same declaration.

[Constructor lookup](../Appsectarium.Core/Languages/Kotlin/KotlinSpringBeans.cs#L78) reads `@Qualifier` and `@param:Qualifier`. A unique name and an exact match between the declared return type and parameter type identify a source candidate. Duplicate names, profile conditions, unsupported annotations and unknown types leave selection open. The [WebClient integration](../Appsectarium.Core/Languages/Kotlin/KotlinWebClient.cs#L77) keeps the qualifier text and constant locations even when no factory can be selected. Runtime activation and unqualified `@Primary` selection remain outside this lookup.

The [formatter tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinSpringBeanTests.cs) check the qualifier text, constant definitions and factory location separately. The [JVM reference](../tests/jvm-reference/src/test/kotlin/cards/KotlinWiringTest.kt) verifies the effect of profiles and name precedence. An enclosing object member takes precedence over an explicit import alias, which in turn takes precedence over a same-named top-level constant in the caller's file.

### Implemented Kotlin named arguments and defaults

The [argument binder](../Appsectarium.Core/Languages/Kotlin/KotlinArguments.cs) maps arguments to the parameters of a known declaration. Each supplied argument keeps its original caller index and location. An omitted argument uses the default expression and location in the declaring file. For example, in `label(color: String = STYLE, title: String)`, a call to `label(title = "A")` takes `STYLE` from the helper's file even when the caller defines another `STYLE`.

[Top-level functions](../Appsectarium.Core/Languages/Kotlin/KotlinFunctions.cs#L64) and [member calls](../Appsectarium.Core/Languages/Kotlin/KotlinReviewProject.cs#L95) use the same binding rules. The binder also accepts a supplied primary constructor declaration. Positional arguments may follow named arguments until a name changes the order. Unknown or repeated names, missing required parameters, ambiguous overloads, varargs, generic signatures and trailing lambdas remain unresolved.

The [source tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinArgumentTests.cs) cover reordered calls, default expressions, caller indices and source locations. The [Kotlin compiler tests](../tests/jvm-reference/src/test/kotlin/cards/KotlinValuesTest.kt) check the runtime values. A dynamic default can have a known location and an unknown value.

### Implemented Kotlin helper results

The [string evaluator](../Appsectarium.Core/Languages/Kotlin/KotlinLiterals.cs#L112) uses the arguments bound to each call of a unique top-level helper in the same module. For example, if a helper copies `title` into `val copy` and returns `"card-$copy"`, then `label("A") + "/" + label("B")` yields `card-A/card-B`. The result cites the helper and the local declaration. An unknown argument leaves the known text fragments and the caller's reference available.

[Eligible returns](../Appsectarium.Core/Languages/Kotlin/KotlinFunctions.cs#L79) include simple expression bodies and explicit string returns through immutable locals. Evaluation follows one helper at a time and shares the expression budget across calls. It leaves overloaded, recursive and dynamically dispatched calls unresolved. An unused initializer that calls another function also prevents an exact result.

The [source tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinHelperTests.cs) check project and selected-file results, imported aliases, shadowing and different arguments to the same helper. The [JVM reference tests](../tests/jvm-reference/src/test/kotlin/cards/KotlinValuesTest.kt) check the results of repeated calls and omitted defaults.

### Implemented Kotlin data class properties and copies

The [data class evaluator](../Appsectarium.Core/Languages/Kotlin/KotlinDataClasses.cs) follows direct constructors and immutable local aliases of a unique top-level data class in the same module. Constructor defaults apply when creating the object. Each generated `copy()` gets its omitted arguments from the current receiver. For example, if the default color is blue, `Card("A", "red").copy(title = "B")` still has a red caption. Changing the color on a subsequent copy leaves both earlier cards unchanged.

[Expression getters](../Appsectarium.Core/Languages/Kotlin/KotlinLiterals.cs#L81) read constructor properties on the current instance. Arguments keep their original scope. An unknown replacement title leaves the known color available as a fragment. Mutable constructor properties, ambiguous types and block getters remain unresolved. A declared `copy` method prevents the evaluator from assuming generated copy behavior.

The [source tests](../tests/Appsectarium.Tests/Languages/Kotlin/KotlinDataClassTests.cs) check the values and declaration locations in project and selected-file runs. The [JVM reference tests](../tests/jvm-reference/src/test/kotlin/cards/KotlinValuesTest.kt) check default and explicit colors across successive copies.

### Subsequent Kotlin changes

| Plan row | Current support | Remaining acceptance check |
|---|---|---|
| 9. Mixed JVM declarations (deferred) | [JVM inheritance](../Appsectarium.Core/Languages/Kotlin/KotlinJvmInheritance.cs) follows selected source-visible class hierarchies. | Bind a Kotlin implementation to the Java `Formatter` interface and resolve Java `Labels.CARD` in a Kotlin qualifier. Include a same-named declaration from another package. |
| 10. Every change | [Project scanning](../Appsectarium.Core/Languages/Kotlin/KotlinScanner.cs) indexes discovered files and reports selected files. | Compare project and selected-file results with the same supporting declarations. Remove a required file and check the explanation for the unresolved value. |

### How to verify Kotlin progress

[KotlinValuesTest](../tests/jvm-reference/src/test/kotlin/cards/KotlinValuesTest.kt) and [KotlinWiringTest](../tests/jvm-reference/src/test/kotlin/cards/KotlinWiringTest.kt) establish the compiler and Spring behavior. The wiring example combines several later steps. Check the resolved text, its declaration and the selected bean independently. Mark each step complete when a corresponding [Appsectarium test](../tests/Appsectarium.Tests/Languages/Kotlin) checks the result and its source or reason for uncertainty.

Run both suites from the repository root with the [JVM prerequisites](../tests/README.md#optional-jvm-reference-tests).

```sh
dotnet test --project tests/Appsectarium.Tests/Appsectarium.Tests.csproj -c Release -- --filter-namespace Appsectarium.Kotlin.Tests
mvn -f tests/jvm-reference/pom.xml clean test
```

For a project regression check, reuse the pinned [Spring Petclinic Kotlin](kotlin-parity-audit.md) and [KotlinConf and Komga snapshots](kotlin-parity-audit.md#additional-project-snapshots). Compare the same source, worker count and build type on both revisions. Record scan and inventory times separately and explain any changes to the saved results. [Paired timing and inventory tools](../benchmarks/review/README.md)

## Implementation order

Rows 1 and 2 are independent. Kotlin rows 2–5 cover the first Spring example with explicit qualifiers. Kotlin rows 6 and 7 cover argument binding and helper results. Rows 8–10 are independent follow-ups, with a source location or uncertainty reason included from the first change. Cost is a relative estimate.

| Order | Work and rationale | First acceptance example | Cost |
|---|---|---|---|
| 1 | **Java string constants.** Preserve stable local expressions. Add same-class compile-time string fields to the general literal evaluator. This makes one frequently reused declaration available to more than one caller. | A class declares `static final String STYLE = "plain"`. A local variable also named `STYLE` takes precedence in its scope. An explicit class reference still means the field. A final field initialized from the environment has no known text. | Small |
| 2 | **Kotlin strings and templates (implemented).** Concatenation and simple interpolation share exact values, fragments and declaration lookup. | With `const val STYLE = "plain"`, both `"card-" + STYLE` and `"card-$STYLE"` yield `card-plain`. An unknown suffix leaves only the prefix known. | Small |
| 3 | **Fixed choices and control flow (Kotlin implemented).** Distinguish one exact result from several possible literal results. Account for the point where a value is read. | Two branches returning `"blue"` agree. Red versus blue has no single value. A copy of a name made before reassignment retains its earlier value. A return inside a lambda does not end its caller. | Medium |
| 4 | **Declaration identity across files (Kotlin constants implemented).** Resolve package, imports, aliases, visibility and module ownership before extending constants or registrations across files. | Two packages declare `Labels`. A Java explicit import and Kotlin import alias each select their own declaration. Two unresolved module candidates remain ambiguous. | Medium |
| 5 | **Spring constructor injection (Kotlin explicit qualifiers implemented).** Explain the distinction between a compatible class, a declared bean and the runtime instance. | Two formatters implement the same interface. A literal qualifier points to one compatible source declaration. Duplicate names, an unknown condition or a missing declaration leave the runtime choice open. | Medium |
| 6 | **Call signatures and defaults (Kotlin binding implemented).** Java overloads with the same number of parameters remain open. Defer generic substitution. | Reordering Kotlin arguments preserves which parameter supplies the title. An omitted argument uses its declared default. Java string and integer overloads remain distinct. | Medium |
| 7 | **Simple helper results (Kotlin implemented).** Cover direct string returns and immutable local copies before considering chains. | Calling the same label helper with `"A"` and `"B"` produces independent results. A recursive or overridable helper with no unique body stays unresolved. | Medium |
| 8 | **Object members and copies (Kotlin implemented).** Compare Java records, trivial getters and Kotlin data classes. Distinguish a stored field from a computed property. | A copied card with a new title retains its original color. An unrelated object's title and a custom getter are independent. | Medium |
| 9 | **Mixed JVM declarations.** Verify Java and Kotlin references to the same declared interface before widening inheritance support. | A Kotlin class implements a Java formatter interface. The same short name in another package does not change its identity. | Larger |
| 10 | **Explanations and incremental consistency.** Carry a declaration location or a short reason for uncertainty with each feature. Reuse existing reporting surfaces. | Opening the same example as a selected file or as a project gives the same answer when the same declarations are available. Missing supporting files yield an explicit unknown. | Small per change |

### First end-to-end example

Use two small files per language. A labels file defines a compile-time style name and a second file declares two formatter beans plus a constructor that requests one of them. Verify the style text, the constant declaration and the matching bean declaration as three separate assertions. Repeat with a shadowed name, two declarations sharing the same qualifier and a profile-controlled bean. A correct answer can have exact text and unresolved wiring at the same time.

### Keep three questions separate

- **Is there one text value?** A fixed prefix, a final reference and a choice between literals each convey less information than one exact string. The existing [LiteralFact](../Appsectarium.Core/Scanning/LiteralFact.cs#L21) supports known, partial and unknown results. Do not invent a single value for multiple choices.
- **Which declaration does the name mean?** A successful type lookup alone says nothing about which bean is active. Record the declaring file and position when known.
- **What is knowable from source?** A declaration guarded by a runtime profile remains conditional. A project index cannot establish the deployed configuration.

## What the implementation already does

The comparison covers the [C# implementation and templates](../Appsectarium.Core/Languages/Dotnet), [Java](../Appsectarium.Core/Languages/Java) and [Kotlin](../Appsectarium.Core/Languages/Kotlin). The entries below distinguish general language support from behavior available only in a particular subsystem.

| Area | C# reference | JVM starting point and decision |
|---|---|---|
| Values | [C# literals](../Appsectarium.Core/Languages/Dotnet/CsharpLiterals.cs#L78) retain references, concatenate strings and render simple interpolations. | [Java Literal](../Appsectarium.Core/Languages/Java/JavaEvidence.cs#L107) already handles stable locals and partial concatenations. It excludes fields. Kotlin [Literal](../Appsectarium.Core/Languages/Kotlin/KotlinLiterals.cs) resolves strings and retains fragments. [FixedText](../Appsectarium.Core/Languages/Kotlin/KotlinEvidence.cs#L158) also checks literal alternatives. |
| Branches and writes | [C# flow](../Appsectarium.Core/Languages/Dotnet/CsharpFlow.cs) recognizes terminating branches. [Reference handling](../Appsectarium.Core/Languages/Dotnet/CsharpHandoffReferences.cs) distinguishes a copy from a later change. | [Java](../Appsectarium.Core/Languages/Java/JavaEvidence.cs#L92) recognizes constant conditions including loops and ternaries. Kotlin evaluates [simple branches](../Appsectarium.Core/Languages/Kotlin/KotlinLiterals.cs#L134), checks [writes at the read](../Appsectarium.Core/Languages/Kotlin/KotlinSyntax.cs#L205) and respects [callback boundaries](../Appsectarium.Core/Languages/Kotlin/KotlinEvidence.cs#L135). C# ref and out syntax has no direct port. |
| Projects and imports | [Project boundaries](../Appsectarium.Core/Languages/Dotnet/DotnetProjects.cs) and [declaration scopes](../Appsectarium.Core/Languages/Dotnet/CsharpHandoffBindings.cs#L11) keep same-named types separate. | [JavaProject](../Appsectarium.Core/Languages/Java/JavaProject.cs) already indexes qualified types. [Kotlin JVM inheritance](../Appsectarium.Core/Languages/Kotlin/KotlinJvmInheritance.cs) already reads selected Java declarations. Defer full Maven or Gradle evaluation. |
| Dependency injection | [C# registrations](../Appsectarium.Core/Languages/Dotnet/CsharpHandoffRegistrations.cs) distinguish explicit registration from a class implementing a contract. | [Java project lookup](../Appsectarium.Core/Languages/Java/JavaProject.cs#L22) checks qualified type uniqueness. [Kotlin Spring lookup](../Appsectarium.Core/Languages/Kotlin/KotlinSpringBeans.cs) matches explicit names and aliases by declared type. Runtime profiles, unqualified primary selection and component scanning remain open. |
| Arguments and helper results | [C# call tests](../tests/Appsectarium.Tests/Languages/Dotnet/CsharpHandoffTests.cs) cover named, optional and generic signatures. | [Kotlin argument binding](../Appsectarium.Core/Languages/Kotlin/KotlinArguments.cs) maps reordered arguments and omitted defaults. [Helper evaluation](../Appsectarium.Core/Languages/Kotlin/KotlinLiterals.cs#L112) uses those bindings for each call. Java's method lookup uses name and arity in the project linker. |
| Models and persistence | C# indexes model metadata [across files](../Appsectarium.Core/Languages/Dotnet/CsharpScanner.cs#L105). | [Java accessors](../Appsectarium.Core/Languages/Java/JavaModelAccessors.cs), [Java stored values](../Appsectarium.Core/Languages/Java/JavaStoredValues.cs) and [Kotlin storage adapters](../Appsectarium.Core/Languages/Kotlin/KotlinStorageAdapters.cs) have JVM-specific support. Preserve it. A common property name alone does not establish object identity. |
| Review and reporting | [C# grouping](cross-file-coverage.md#grouping-converging-calls) can present several sites together while preserving individual IDs. | Keep explanations separate from review decisions. Defer grouping changes until there is a concrete duplicate-reading problem. |

## Framework and feature boundaries

| Existing area | Decision |
|---|---|
| ASP.NET controllers, Minimal APIs, RPC and legacy web | Use Spring MVC for the first Java and Kotlin examples. Keep JAX-RS and Ktor as distinct registration models. Retain [Ktor module and route support](../Appsectarium.Core/Languages/Kotlin/KotlinKtorMounts.cs). No WCF or Web Forms port. |
| EF, database APIs and model metadata | Keep Spring Data and JVM persistence semantics. Existing Java and Kotlin support merits regression coverage. A new ORM abstraction is outside the first changes. |
| Razor, Blazor, Web Forms and response rendering | The [template pass](../Appsectarium.Core/Languages/Dotnet/Templates) is separate from ordinary C# analysis. JSP and Thymeleaf API recognition does not imply a full template parser. Defer template engines. |
| Files, uploads, archives, process APIs, HTTP, redirects, logging and response output | These are API families with different platform contracts. Keep the existing adapters separate from general string and declaration semantics. |
| Serialization, XML, directory services, identity, authorization, cookies, crypto and signing | Platform-specific behavior requires its own specification. No automatic mapping from .NET rules to JVM libraries. |
| Broad multi-call traversal, generated code and runtime frameworks | Defer until a concrete language example needs these features. No universal hop target, build execution or framework startup. |

## Definition of done

For each change, add small source-only tests alongside the [Java](../tests/Appsectarium.Tests/Languages/Java) or [Kotlin](../tests/Appsectarium.Tests/Languages/Kotlin) suites. Cover a known result, a same-name alternative and an unresolved case. Assert the exact result and source location when available. Use ordinary labels, colors, cards and formatters. No vulnerable application is needed.

The one-second rule still applies if a run is observed to slow down by more than one second. Recheck that case and simplify or narrow the change if it repeats. The [timing tools](../benchmarks/review/README.md) remain optional.
