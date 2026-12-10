# Develop Appsectarium

## Build and run

Install the .NET 11 SDK, CMake 3.20 or later, and a host C toolchain. The first build restores packages from NuGet. CMake builds the native filesystem helpers. The managed runtime, external scanners, lexers, and compressed parse tables are checked in and build with the .NET SDK.

Run these from the repository root.

```sh
dotnet build Appsectarium.slnx -c Release
dotnet run --no-build -c Release --project Appsectarium.Cli -- scan ./Appsectarium.Core --format candidates
dotnet run --no-build -c Release --project Appsectarium.Cli -- investigate structural ./Appsectarium.Core --language csharp --pattern 'Console.WriteLine($VALUE)'
dotnet test --solution Appsectarium.slnx -c Release
```

On Linux x64 with GCC and the .NET Native AOT prerequisites, publish and run the standalone scanner.

```sh
dotnet publish Appsectarium.Cli -c Release -r linux-x64 -p:PublishAot=true -p:CppCompilerAndLinker=gcc -o publish
./publish/appsectarium --version
```

Keep the native filesystem and SQLite libraries beside the executable. The CMake build targets the host architecture. CI builds and tests archives for all four [preview platforms](dotnet-preview.md).

Maintainers can regenerate the checked-in grammar archives with `python3 native/vendor/refresh.py`. It downloads C files and headers from the pinned upstream revisions and verifies them against `native/vendor/packages.lock`. [Build workflow](https://github.com/dotnetarium/appsectarium/blob/main/.github/workflows/build-and-test.yml) · [Test projects](https://github.com/dotnetarium/appsectarium/blob/main/tests/README.md)

## Build release candidates with macOS JIT

The standard release builds Native AOT for Linux, Windows, Intel macOS, and Apple Silicon. Both Mac binaries compile on Intel macOS. To run the native Apple Silicon solution, standalone ZIP, and tool tests separately, dispatch **Build and test** for the intended ref with `verify_apple_silicon` enabled. [Build workflow](https://github.com/dotnetarium/appsectarium/blob/main/.github/workflows/build-and-test.yml) · [Publish workflow](https://github.com/dotnetarium/appsectarium/blob/main/.github/workflows/publish.yml)

Run **Build mixed Appsectarium artifacts** from the Actions tab to try fully trimmed, self-contained JIT builds on both Mac architectures. This manual workflow uses Native AOT on Linux and Windows. Both Mac builds run on Intel macOS. Download the combined Mac ZIP from `appsectarium-macos-jit`, the other standalone ZIPs from `appsectarium-preview-<rid>`, or the single NuGet bundle from `appsectarium-dotnet-tool`. These are CI artifacts for local install and testing. [Mixed artifacts workflow](https://github.com/dotnetarium/appsectarium/blob/main/.github/workflows/mixed-artifacts.yml)

The mixed build checks the cross-built ARM64 libraries and runs the ZIP and tool smoke tests on Intel macOS. Enable `verify_apple_silicon` to run the ARM64 solution, standalone ZIP, and tool tests on Apple Silicon.

## Find the implementation

| Location | Responsibility |
| --- | --- |
| `Appsectarium.Cli` | Command options, dispatch, and terminal output. |
| `Appsectarium.Core/Workspace` | Source discovery, ranges, ignore rules, and changed-file scopes. |
| `Appsectarium.Core/Scanning` and `Appsectarium.Core/Languages` | Scan orchestration, language passes, evidence, and bounded paths. |
| `AstGrep` and `Appsectarium.Core/Queries` | Managed parsing and matching, source lookups, and structural queries. |
| `Appsectarium.Core/Review` and `Appsectarium.Turso` | Inventories, planning, state, memory, replication, and publication. |
| `Appsectarium.Core/Reporting` and `Appsectarium.Core/Contracts` | Output formats, serialization, and persisted schemas. |
| `Appsectarium.Core/Evaluation` | Scan benchmarks and offline review evaluation. |

The .NET port retains the reference rule and outline catalogs and uses the pinned Tree-sitter grammars. The migration record tracks what changed from the standalone scanner and gives parity comparisons at specific versions. [Migration record](https://github.com/dotnetarium/appsectarium/blob/main/MIGRATION.md)

## Add a detector or a language

Start with the catalog when an existing pass can recognize the operation or relationship. Inspect the expansion, verify it with fixtures, and check the affected review outcomes. [Rule authoring guide](https://github.com/dotnetarium/appsectarium/blob/main/docs/rule-catalog.md)

For a new language pass, discovery plans the scope once and the scanner calls each pass on its language batch. The pass owns its parser, compiled rules, indexes, and workers. The scanner combines evidence, paths, coverage, and diagnostics in report order. [Pass registry](https://github.com/dotnetarium/appsectarium/blob/main/Appsectarium.Core/Scanning/LanguageScan.cs)

1. Add the analyzer under `Appsectarium.Core/Languages/<family>/` and register the grammar IDs and embedded template extensions. Map any new extension in repository discovery.
2. Implement `LanguageEvidence Scan(SourceFile[] files, ScanContext context)`. Return coverage for every selected file, including unreadable files and parse failures, plus active rule IDs and any diagnostics. Use `FileEvidence<T>` for project-wide linking. Register new wire records on `EvidenceItem`.
3. Use `context.Workers` for file-level parallelism. Build cross-file indexes before gathering results. On impact scans, `context.Discovered` gives surrounding files for resolution. Emit results for the input batch.
4. Keep language-specific review context under the language's `Review/` directory and connect it through the review dispatcher. Put embedded-language readers under `Templates/`.

Check cross-file resolution, coverage, review admission, and Release Native AOT performance. [Language-port checklist](https://github.com/dotnetarium/appsectarium/blob/main/docs/language-port-checklist.md) · [Ruby pass example](https://github.com/dotnetarium/appsectarium/blob/main/Appsectarium.Core/Languages/Ruby/RubyScanner.cs)

## Measure performance and check compatibility

Use `scan --timings` or `investigate review-inventory --timings true` for a JSON profile on standard error. The normal result still goes to standard output. The profile includes discovery and reading, parsing and indexing, structural patterns, path analysis, and finalization. Java also breaks out grammar initialization, catalog loading, pattern compilation, materialization, and JSON output. Cached marker continuations report zero scan work. [Scan performance comparisons](https://github.com/dotnetarium/appsectarium/blob/main/benchmarks/scan/README.md)

```sh
appsectarium benchmark ROOT --manifest PATH --format json
appsectarium evaluate prepare ROOT --manifest PATH
```

The benchmark runs each v0.19.0 manifest fixture twice to check deterministic evidence, paths, and coverage. Add `--include-optional` to include optional corpora. Manifests and fixtures resolve within the workspace root.

Evaluation prepares matched trials with source, source and evidence, or source and candidates. Use `evaluate review-prepare` for per-packet verdict trials. Score responses with `evaluate score` or `evaluate review-score` using the same root, manifest, and `--responses FILE`. Pack IDs bind responses to the original inputs. Packs include source text. With v0.19.0 manifests, the default scan disables secret detection, the .NET matched-source path accepts C# files, and verdict selection requires a matching language, location, and optional rule ID. Use `investigate review-jobs` or `investigate review-bundles` for standalone template packets without a language field.

## Use the matcher from code

Compile a pattern once and reuse it across syntax trees. Capture ranges are UTF-8 byte offsets. Read captures before advancing to the next match.

```csharp
using AstGrep;

var pattern = new Pattern(Language.Csharp, "Console.WriteLine($VALUE)");
var tree = new SyntaxTree(Language.Csharp, File.ReadAllBytes("Program.cs"));
var matcher = pattern.ForTree(tree);
foreach (int node in matcher.FindAll())
{
    if (matcher.Capture("VALUE") is { } value)
        Console.WriteLine(System.Text.Encoding.UTF8.GetString(tree.Source[value.Start..value.End]));
}
```

Use `PatternSet<T>` with a selector for each rule's compiled pattern. `set.ForTree(tree).FindAll()` returns each rule, node index, and capture matcher in document order.

The parser stores visible nodes in a depth-first array. Matchers read UTF-8 spans, share grammar symbol names and compiled patterns across file workers, and filter by required literals and syntax kinds. JSON locations use byte offsets and one-based Unicode scalar columns, with template-specific conventions documented in coverage. Source-generated serialization supports JIT and Native AOT.
