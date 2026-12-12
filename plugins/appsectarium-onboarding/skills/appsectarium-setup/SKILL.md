---
name: appsectarium-setup
description: Install, connect, or troubleshoot Appsectarium for a Codex workspace. Use when someone asks to set up the scanner, review skill, or local MCP server.
---

# Set up Appsectarium in Codex

1. Identify the checkout the user intends to review. Run `appsectarium --version` and `appsectarium setup --help` with the local executable. If it is missing, use the [official installation guide](https://github.com/dotnetarium/appsectarium/blob/main/docs/dotnet-preview.md) to select the matching NuGet package or platform ZIP. If the workspace already pins an Appsectarium version, use that release.
2. When the user requests configuration, run `appsectarium setup --agent codex --source-root . --scope project` from that checkout. Use the native executable on PATH. If the installed release predates project setup, follow the [user-scope instructions](https://github.com/dotnetarium/appsectarium/blob/main/docs/local-mcp.md#choose-where-to-register-mcp). Review existing custom settings or skill edits before changing them.
3. Repeat the setup command with `--check` if the installed release supports it. Report the checkout and any remaining setup issue. Have the user open a fresh trusted Codex session and select `$appsectarium` from the matching local release. The [first-review quickstart](https://github.com/dotnetarium/appsectarium/blob/main/docs/local-mcp.md#run-your-first-review) supplies a starting prompt.
