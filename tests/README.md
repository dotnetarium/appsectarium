# Testing Appsectarium

Run the suite from the repository root with the .NET 11 SDK and the same CMake and C toolchain used to build the scanner.

```sh
dotnet test --solution Appsectarium.slnx -c Release
dotnet test --project tests/AstGrep.Tests/AstGrep.Tests.csproj -c Release
dotnet test --project tests/Appsectarium.Turso.Tests/Appsectarium.Turso.Tests.csproj -c Release
dotnet test --project tests/Appsectarium.Tests/Appsectarium.Tests.csproj -c Release -- --filter-namespace Appsectarium.JavaScript.Tests
dotnet test --solution Appsectarium.slnx -c Release --coverlet --coverlet-output-format cobertura --results-directory TestResults --results-directory-layout per-module
```

The solution uses xUnit v3 on Microsoft.Testing.Platform. The coverage command writes per-project Cobertura XML reports. These runs use original local fixtures and need no reference scanner, language servers, external services, or application framework installations.

| Location under `tests/` | Contracts under test |
| --- | --- |
| `AstGrep.Tests` | Managed tree rows, UTF-8 ranges, error recovery, parser reuse, capture rollback, variadic matching, pattern-set dispatch and outline extraction |
| `Appsectarium.Turso.Tests` | Hrana transaction requests and replies, page updates, SQLite change records and replica WAL recovery |
| `Appsectarium.Tests/Core` | Source ranges, repository discovery, deterministic mixed-language scans, change scopes and fingerprints, candidate identity, review pagination, saved requests and response validation |
| `Appsectarium.Tests/Languages/Dotnet` | ASP.NET request binding, WCF signatures, API ownership, SQL parameters, process arguments, C# recovery, Razor, Blazor and Web Forms |
| `Appsectarium.Tests/Languages/JavaScript` | Express paths, TypeScript aliases and workspace exports, scoped output, React callers, Angular templates, Vue and EJS offsets |
| `Appsectarium.Tests/Languages/Java` | Managed AST matches, Servlet and JDBC paths, Spring handoffs and security policies, archive containment, XML controls, and review admission |
| `Appsectarium.Tests/Languages/Kotlin` | Package and lexical shadowing, Spring MVC and Ktor request paths, exact JDBC operands and prepared-statement context, scripts, impact scope, and mutation review admission |
| `Appsectarium.Tests/Languages/Go` | Import and receiver binding, request paths, SQL proof and review grouping, and module-scoped summaries |
| `Appsectarium.Tests/Languages/Rust` | Imported extractors and SQL, Cargo modules and path dependencies, cross-crate input paths, local length proofs, and source-bound buffer, shared-state and credential reviews |
| `Appsectarium.Tests/Languages/Cpp` | Native call navigation, local buffer evidence, preprocessor availability and reachability |
| `Appsectarium.Tests/Languages/Ruby` | Cross-file Rails ancestry, Ruby library and call-shape recognition, unreadable source and syntax errors |

For a new language pass, add a folder under `Appsectarium.Tests/Languages` and use the namespace `Appsectarium.<Language>.Tests` for focused runs. Put cross-language behavior in `Appsectarium.Tests/Core`.

Use `TestRepository` in `Appsectarium.Tests/Support` for scanner and review tests that need multiple files, manifests or a changed-file scope. It creates an isolated temporary directory and removes it after the test. Assert the observable contract that matters, such as an exact capture range, the source and sink IDs on a path, or the absence of evidence for an unrelated call.

## Optional JVM reference tests

With JDK 17 or 21 and Maven 3.9, run the [Java and Kotlin examples](jvm-reference) independently of the .NET suite. The first run downloads the compiler, JUnit and Spring dependencies from Maven Central.

```sh
mvn -f tests/jvm-reference/pom.xml clean test
```

The examples use only cards, labels and formatters. They include both Java compiler diagnostics and runtime assertions. They check the behavior of the languages and a local Spring context. They never invoke Appsectarium or start a server.

| Test | Behavior |
| --- | --- |
| [JavaCompilerTest](jvm-reference/src/test/java/cards/JavaCompilerTest.java) | Compile-time constant versus a runtime initializer in an annotation, including the compiler diagnostic and source line |
| [JavaValuesTest](jvm-reference/src/test/java/cards/JavaValuesTest.java) | Class and local constants, import precedence, records, copies and overloads |
| [KotlinValuesTest](jvm-reference/src/test/kotlin/cards/KotlinValuesTest.kt) | Templates, aliases, different branch results, local returns, named arguments, defaults and copies |
| [JavaWiringTest](jvm-reference/src/test/java/cards/JavaWiringTest.java) | Explicit bean name, profile-dependent availability and ambiguous qualifier |
| [KotlinWiringTest](jvm-reference/src/test/kotlin/cards/KotlinWiringTest.kt) | A Java annotation constant names a Kotlin bean implementing a Java interface. A qualifier selects its alias even with a different primary bean |

## Optional JavaScript and TypeScript reference tests

Use Node.js 22 or later and npm. The [language parity guide](../docs/language-semantics-parity.md) relates these examples to C# and the JVM suite.

```sh
cd tests/js-reference
npm ci --ignore-scripts --no-audit --no-fund
npm test
```

TypeScript compiles in strict mode before Node runs the examples. The [JavaScript tests](js-reference/javascript.test.mjs) use CommonJS and compiled ES modules. The [TypeScript tests](js-reference/typescript.test.ts) distinguish types from runtime values. The [NestJS tests](js-reference/providers.test.ts) use a local application context with explicit tokens. They open no network listener.

## Codex skill activation

Use Python 3.11 or later, Git, Codex on PATH, and the complete extracted Appsectarium package.

```sh
python3 scripts/test-codex-skill-activation.py /path/to/extracted/appsectarium
```

The probe runs Codex and Appsectarium with a temporary checkout and agent profile. A loopback Responses API fixture captures the assembled model requests. Distinct markers identify the installed, workspace, and MCP copies. The probe needs no sign-in or API key.

Codex CLI 0.172.0-alpha.2 loaded the installed body when both delivery paths were configured and `$appsectarium` was selected. With no selection, the request carried the installed skill description. With MCP alone, the named invocation loaded no body. An explicit MCP resource read added the MCP body to the turn. A same-name workspace copy made the named invocation ambiguous, and exact file selection loaded each requested copy. [Activation probe](../scripts/test-codex-skill-activation.py)
