# Appsectarium

Appsectarium scans source code for security review without building or running the application. It shows where a lead came from, what the code does with the input, and which protections it could trace. A saved review keeps the evidence behind each decision and the questions still open, so the next reviewer can pick up where you left off.

The .NET scanner supports C#, ASP.NET templates, C and C++, Go, Java, Kotlin, JavaScript and TypeScript, PHP, Ruby, Rust, and a subset of Python evidence rules. Coverage varies by language and framework. [Language coverage](docs/dotnet-coverage.md)

## Get Appsectarium

Download the ZIP for your platform from a successful **Build and test** run. Extract the whole archive and add that directory to your PATH, or call the executable by its full path. The archive includes the scanner, its native libraries, and the matching agent skill. [Build and test downloads](https://github.com/dotnetarium/appsectarium/actions/workflows/build-and-test.yml) · [Installation guide](docs/dotnet-preview.md)

## Scan a repository

Run from the repository root. Start with the whole tree, or limit a scan to the files you changed locally.

```sh
appsectarium scan . --format candidates
appsectarium scan . --changed-from HEAD --diff-mode files --format candidates
```

The second command includes staged, unstaged, and unignored untracked changes. Candidates are leads to verify against the code. To scan a committed PR, pick an output format, or query a source pattern, see the [scanning guide](docs/scanning.md).

## Review with a coding agent

Install the skill and connect the local scanner from the checkout you want to review.

```sh
appsectarium setup --agent codex --source-root .
```

Use `claude` for Claude Code or `vscode` for the Copilot harness in VS Code. Then give your agent the repository, the review scope, and any questions to check. [Agent setup](docs/local-mcp.md)

> Use the Appsectarium security skill to review this repository in Value mode. Check whether updates to an account require the caller to own it. Cite the deciding source and save the review.

- **Value** starts with the strongest scanner leads and any named checks you asked for.
- **Comprehensive** widens the review to more of the agreed scope. A follow-up can save its threat model, including flows, checks, and the evidence that settled them.
- **Fast** and **Full** are optional audits of a saved result. Fast checks specific points of evidence. Full independently reassesses the selected results.

The same workflow covers a repository, local changes, or a PR. It can review named checks even when the scanner finds zero candidates. [Review setup and reports](docs/review.md)

## Pick up a saved review

Keep the saved attempt and its local review memory. Use the same repository key and stream for the next review. Resume open questions, bring in SARIF leads from another scanner, or compare the new revision with a saved baseline to see which answers need another look. [Review memory, threat models, and delta checks](docs/review-memory.md)

Based on the .NET implementation of Mehscan. [Source snapshot](https://github.com/meh-security/mehscan-dotnet/tree/0ad1b21294dc244e5461e985a56186b1e56faa2f)

[All documentation](docs/README.md) · [Build from source](docs/development.md)

## License

Appsectarium's own C# code is licensed under the Apache License, Version 2.0. [Apache 2.0 license](LICENSE)

Code adapted from ast-grep, Tree-sitter, and TreeSitter.Managed retains its upstream MIT terms. The bundled grammars and other third-party components carry their respective licenses and copyright notices. [Third-party notices](THIRD-PARTY-NOTICES.txt)
