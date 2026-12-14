# Appsectarium

Appsectarium scans source code for security review without building or running the application. It shows where a lead came from, what the code does with the input, and which protections it could trace. A saved review keeps the evidence behind each decision and the questions still open, so the next reviewer can pick up where you left off.

The .NET scanner supports C#, ASP.NET templates, C and C++, Go, Java, Kotlin, JavaScript and TypeScript, PHP, Ruby, Rust, and a subset of Python evidence rules. Coverage varies by language and framework. [Language coverage](docs/dotnet-coverage.md)

## Get Appsectarium

Download a ZIP for your platform or install the versioned .NET tool through NuGet. Both include the native scanner, local MCP server, and matching agent skill. Preview builds are available from GitHub Actions. [Installation guide](docs/dotnet-preview.md)

## Scan a repository

Run from the repository root. Start with the whole tree, or limit a scan to the files you changed locally.

```sh
appsectarium scan . --format candidates
appsectarium scan . --changed-from HEAD --diff-mode files --format candidates
```

The second command includes staged, unstaged, and unignored untracked changes. Candidates are leads to verify against the code. To scan a committed PR, pick an output format, or query a source pattern, see the [scanning guide](docs/scanning.md).

## Review with a coding agent

Connect Appsectarium to Codex, Claude Code, or the Copilot harness in VS Code. The quickstart takes you from connecting the scanner through saving and reopening your first review. [First review with an agent](docs/local-mcp.md#run-your-first-review)

- **Fast** checks the strongest signals and the evidence that could change the report.
- **Standard** is the default. It also investigates plausible risks with a concrete caller, producer, or control check, adding the exact IDs supported by that evidence.
- **Full** accounts for every admitted item and required check within the selected scope.

The same static workflow covers a repository, PR, or delta. Every preset verifies controls from source and supplied evidence and saves progress for resumption. [Review workflow](docs/review-effort.md) · [Static review scope](docs/review-effort.md#static-review-scope)

## Pick up a saved review

Keep the saved attempt and its local review memory. Use the same repository key and stream for the next review. Resume open questions, bring in SARIF leads from another scanner, or compare the new revision with a saved baseline to see which answers need another look. [Review memory, threat models, and delta checks](docs/review-memory.md)

Based on the .NET implementation of Mehscan. [Source snapshot](https://github.com/meh-security/mehscan-dotnet/tree/0ad1b21294dc244e5461e985a56186b1e56faa2f)

[All documentation](docs/README.md) · [Build from source](docs/development.md)

## License

Appsectarium's own C# code is licensed under the Apache License, Version 2.0. [Apache 2.0 license](LICENSE)

Code adapted from ast-grep, Tree-sitter, and TreeSitter.Managed retains its upstream MIT terms. The bundled grammars and other third-party components carry their respective licenses and copyright notices. [Third-party notices](THIRD-PARTY-NOTICES.txt)
