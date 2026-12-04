# Connect Appsectarium to a local agent

The local Model Context Protocol (MCP) server runs from the same executable as the shell CLI. It scans a checkout on your machine and returns candidates and source excerpts for review.

## Install the skill and connect the scanner

Install Appsectarium from NuGet or extract the complete ZIP somewhere outside the checkout. Then run setup from the checkout. On Windows, invoke `appsectarium.exe` when calling the file directly. [Install Appsectarium](dotnet-preview.md)

```sh
appsectarium setup --agent codex --source-root .
```

| Agent | Setup option | User configuration |
| --- | --- | --- |
| Codex | `--agent codex` | Uses the Codex CLI on PATH and installs the skill under `~/.agents/skills`. |
| Claude Code | `--agent claude` | Adds an entry to `~/.claude.json` and installs the skill under `~/.claude/skills`. |
| VS Code with the Copilot harness | `--agent vscode` | Adds an entry to `~/.copilot/mcp-config.json` and installs the skill under `~/.copilot/skills`. |

Setup prints the registered server name and the installed skill path. Reopen the agent and look for the server and the `mehscan-security` skill. Each server entry points to one executable and one checkout. Repeating setup with the same pair reuses its entry. If you also pass `--project-run FILE`, the server can read that review's status. [Codex MCP](https://developers.openai.com/codex/mcp) · [Claude Code MCP](https://code.claude.com/docs/en/mcp) · [VS Code MCP](https://code.visualstudio.com/docs/agents/reference/mcp-configuration)

Keep each extracted release or pinned tool installation in its own directory. Setup makes the selected skill available to the agent and saves a copy by digest. It prints `skill_root` for the matching skill beside the executable and `archived_skill` for the saved copy. When resuming a review, use the original executable and use either original skill path as `--skill-root`. Setup asks you to move an edited or independently installed skill aside before it can replace that copy.

Use `--install-only` to install the skill and print the server configuration for manual registration. For an isolated agent profile, `--profile-home DIR` treats that directory as the user home for setup and writes the corresponding profile paths inside it.

## Configure stdio manually

For another MCP client, use the absolute path to the installed executable as the command and pass `mcp`, `stdio`, `--source-root`, and the absolute checkout path as arguments.

```sh
appsectarium mcp stdio --source-root /path/to/checkout
```

Load `skills/mehscan-security/SKILL.md` from the installed payload to give the agent the complete review workflow.

| Tool | Use |
| --- | --- |
| `scan_candidates` | Scan the whole checkout or compare Git revisions with `changed_from`, an optional `target`, and `merge_base`. Use `diff_mode` with a comparison to choose `full`, `impact`, or `files`. |
| `source_excerpt` | Read a repository-relative `path` between `start_line` and `end_line`, using the CLI's bounded source reader. |
| `review_status` | Read the progress and pending checks for a review bound at startup with `--project-run FILE`. Use a project receipt for the same source root. |

Use the CLI and skill to prepare and record reviews. A server started in a terminal waits for protocol messages on standard input. Its diagnostics go to standard error. [Review CLI](review-cli.md)
