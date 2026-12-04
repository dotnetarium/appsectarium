# Connect Appsectarium to a local agent

The local Model Context Protocol (MCP) server runs from the same executable as the shell CLI. It scans a checkout on your machine and returns candidates and source excerpts for review.

Run this command when configuring a client that starts a local stdio server. Substitute an absolute path to the checkout.

```sh
appsectarium mcp stdio --source-root /path/to/checkout
```

Use the absolute path to the installed executable as the client's command and pass `mcp`, `stdio`, `--source-root`, and the checkout path as its arguments. On Windows use the installed `appsectarium.exe`. Keep the native libraries next to the executable. Load the full skill from the same archive in your agent. [Install the preview](dotnet-preview.md)

| Tool | Use |
| --- | --- |
| `scan_candidates` | Scan the whole checkout or compare Git revisions with `changed_from`, an optional `target`, and `merge_base`. Use `diff_mode` with a comparison to choose `full`, `impact`, or `files`. |
| `source_excerpt` | Read a repository-relative `path` between `start_line` and `end_line`, using the CLI's bounded source reader. |
| `review_status` | Read the progress and pending checks for a review bound at startup with `--project-run FILE`. Use a project receipt for the same source root. |

Use the existing CLI and the skill to prepare and record reviews. A server started in a terminal waits for protocol messages on standard input. Its diagnostics go to standard error. [Review CLI](review-cli.md) · [Codex MCP](https://developers.openai.com/codex/mcp) · [Claude Code MCP](https://code.claude.com/docs/en/mcp) · [VS Code MCP](https://code.visualstudio.com/docs/agents/reference/mcp-configuration)
