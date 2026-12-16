# Java and Kotlin language understanding

**Start with exact strings and declaration identity, then use those facts to explain Spring wiring.** A formatter named by a constant is a useful first example. It exercises string evaluation, scope and registration lookup without requiring an application. The wider backlog covers calls, objects, control flow, project boundaries and framework context.

This plan uses [main at 01e0085d](https://github.com/dotnetarium/appsectarium/tree/01e0085ddf89525832dae80f87e2c872e289d6d55e01508fbcf18d5d9ab496ef) as its baseline. The [optional JVM tests](../tests/README.md#optional-jvm-reference-tests) verify compiler and Spring runtime behavior independently of Appsectarium. The Spring Data query proof is the first scanner change from the Fineract review.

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

## Implementation order

Start with rows 1–2 in separate changes. Rows 3–5 complete the first Spring example. Rows 6–10 are independent follow-ups, with a source location or uncertainty reason included from the first change. Cost is a relative estimate.

| Order | Work and rationale | First acceptance example | Cost |
|---|---|---|---|
| 1 | **Java string constants.** Preserve stable local expressions. Add same-class compile-time string fields to the general literal evaluator. This makes one frequently reused declaration available to more than one caller. | A class declares `static final String STYLE = "plain"`. A local variable also named `STYLE` takes precedence in its scope. An explicit class reference still means the field. A final field initialized from the environment has no known text. | Small |
| 2 | **Kotlin strings and templates.** Give concatenation and simple interpolation the same exact-value and fragment behavior. Reuse existing constant lookup. | With `const val STYLE = "plain"`, both `"card-" + STYLE` and `"card-$STYLE"` yield `card-plain`. An unknown suffix leaves only the prefix known. | Small |
| 3 | **Fixed choices and control flow.** Distinguish one exact result from several possible literal results. Account for the point where a value is read. | Two branches returning `"blue"` agree. Red versus blue has no single value. A copy of a name made before reassignment retains its earlier value. A return inside a lambda does not end its caller. | Medium |
| 4 | **Declaration identity across files.** Resolve package, imports, aliases, visibility and module ownership before extending constants or registrations across files. | Two packages declare `Labels`. A Java explicit import and Kotlin import alias each select their own declaration. Two unresolved module candidates remain ambiguous. | Medium |
| 5 | **Spring constructor injection.** Start with Java and repeat on Kotlin. Explain the distinction between a compatible class, a declared bean and the runtime instance. | Two formatters implement the same interface. A literal qualifier points to one compatible source declaration. Duplicate names, an unknown condition or a missing declaration leave the runtime choice open. | Medium |
| 6 | **Call signatures and defaults.** Prioritize Kotlin named arguments and Java overloads of equal arity. Treat generic substitution as a later increment. | Reordering Kotlin arguments preserves which parameter supplies the title. An omitted argument uses its declared default. Java string and integer overloads remain distinct. | Medium |
| 7 | **Simple helper results.** Cover direct string returns and immutable local copies before considering chains. Reuse Kotlin's existing top-level function summaries. | Calling the same label helper with `"A"` and `"B"` produces independent results. A recursive or overridable helper with no unique body stays unresolved. | Medium |
| 8 | **Object members and copies.** Compare Java records, trivial getters and Kotlin data classes. Distinguish a stored field from a computed property. | A copied card with a new title retains its original color. An unrelated object's title and a custom getter are independent. | Medium |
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
| Values | [C# literals](../Appsectarium.Core/Languages/Dotnet/CsharpLiterals.cs#L78) retain references, concatenate strings and render simple interpolations. | [Java Literal](../Appsectarium.Core/Languages/Java/JavaEvidence.cs#L107) already handles stable locals and partial concatenations. It excludes fields. [Kotlin FixedText and Literal](../Appsectarium.Core/Languages/Kotlin/KotlinEvidence.cs#L158) answer different questions. Preserve [companion constant lookup](../Appsectarium.Core/Languages/Kotlin/KotlinSyntax.cs#L141). |
| Branches and writes | [C# flow](../Appsectarium.Core/Languages/Dotnet/CsharpFlow.cs) recognizes terminating branches. [Reference handling](../Appsectarium.Core/Languages/Dotnet/CsharpHandoffReferences.cs) distinguishes a copy from a later change. | [Java](../Appsectarium.Core/Languages/Java/JavaEvidence.cs#L92) recognizes constant conditions including loops and ternaries. [Kotlin](../Appsectarium.Core/Languages/Kotlin/KotlinEvidence.cs#L135) recognizes return and throw siblings. Keep these strengths. C# ref and out syntax has no direct port. |
| Projects and imports | [Project boundaries](../Appsectarium.Core/Languages/Dotnet/DotnetProjects.cs) and [declaration scopes](../Appsectarium.Core/Languages/Dotnet/CsharpHandoffBindings.cs#L11) keep same-named types separate. | [JavaProject](../Appsectarium.Core/Languages/Java/JavaProject.cs) already indexes qualified types. [Kotlin JVM inheritance](../Appsectarium.Core/Languages/Kotlin/KotlinJvmInheritance.cs) already reads selected Java declarations. Defer full Maven or Gradle evaluation. |
| Dependency injection | [C# registrations](../Appsectarium.Core/Languages/Dotnet/CsharpHandoffRegistrations.cs) distinguish explicit registration from a class implementing a contract. | [Java project lookup](../Appsectarium.Core/Languages/Java/JavaProject.cs#L22) checks qualified type uniqueness. [Kotlin WebClient](../Appsectarium.Core/Languages/Kotlin/KotlinWebClient.cs#L101) already matches a qualified constructor parameter to a source bean in a narrow context. Start with explicitly named beans. Leave primary selection, component scanning, profiles, auto-configuration and proxies for separate decisions. |
| Arguments and helper results | [C# call tests](../tests/Appsectarium.Tests/Languages/Dotnet/CsharpHandoffTests.cs) cover named, optional and generic signatures. | [Kotlin functions](../Appsectarium.Core/Languages/Kotlin/KotlinFunctions.cs#L41) already summarize selected imported helpers. [Review calls](../Appsectarium.Core/Languages/Kotlin/KotlinReviewProject.cs#L205) handle some omitted defaults but reject named calls. Java's method lookup uses name and arity in the project linker. |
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
