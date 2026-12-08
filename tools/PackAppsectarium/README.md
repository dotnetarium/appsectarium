# Appsectarium

Appsectarium scans source code for security review. It records the evidence behind decisions and the questions still open, so the next review can pick up from the saved state.

Install the pinned tool with the .NET 10 SDK or later. Substitute the package version for `VERSION`.

```sh
dotnet tool install --global appsectarium --version VERSION
appsectarium scan . --format candidates
appsectarium setup --agent codex --source-root .
```

The .NET installer selects the native scanner for your platform. Each build includes the local MCP server and matching review skill. Use `claude` for Claude Code or `vscode` for VS Code's Copilot harness.

[Installation guide](https://github.com/dotnetarium/appsectarium/blob/main/docs/dotnet-preview.md) · [Agent setup](https://github.com/dotnetarium/appsectarium/blob/main/docs/local-mcp.md) · [GitHub Releases](https://github.com/dotnetarium/appsectarium/releases)
