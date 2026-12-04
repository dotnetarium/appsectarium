# Connect Appsectarium to a local agent

The Appsectarium skill guides the review. The local Model Context Protocol (MCP) server runs from the same executable as the shell CLI and provides read-only operations for the bound checkout.

## Load the skill on demand

Clients that support Skills over MCP can discover the bundled `appsectarium` skill. Discovery returns its name, description, and a file manifest with SHA-256 digests. The host loads `SKILL.md` when the skill is selected and fetches individual references as needed. The ZIP and the NuGet tool serve the same files that setup installs locally. [Skills over MCP specification](https://modelcontextprotocol.io/seps/2640-skills-extension)

In VS Code, use the Copilot harness and follow its Skills over MCP setup to select the server's skill. The host handles approval and activation. To use MCP as the skill source, register the server with the stdio command below. Codex and Claude Code can use the local skill installed by setup. Their hosts also load the skill on demand. [Skills from MCP servers in VS Code](https://code.visualstudio.com/docs/agent-customization/agent-skills#_use-skills-from-an-mcp-server)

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

Setup prints the registered server name and the installed skill path. Reopen the agent and look for the server and the `appsectarium` skill. Each server entry points to one executable and one checkout. Repeating setup with the same pair reuses its entry. If you also pass `--project-run FILE`, the server can read that review's status. [Codex MCP](https://developers.openai.com/codex/mcp) · [Claude Code MCP](https://code.claude.com/docs/en/mcp) · [VS Code MCP](https://code.visualstudio.com/docs/agents/reference/mcp-configuration)

To reconnect to a saved review, start MCP with the same `--project-run FILE` and keep the journal and database it points to. `review_status` reads the latest saved progress on each call, including after a restart. Continue recording work with the CLI using the saved project and claim. [Review memory](review-memory.md)

If the CLI is interrupted while saving a checkpoint, status reports the last committed progress. Retry the original checkpoint with the same input and operation key. The retry can recover a partially written journal entry and reuse the model revision already saved in the database.

Keep each extracted release or pinned tool installation in its own directory. Setup makes the selected skill available to the agent and saves a copy by digest. It prints `skill_root` for the matching skill beside the executable and `archived_skill` for the saved copy. When resuming a review, use the original executable and use either original skill path as `--skill-root`. Setup asks you to move an edited or independently installed skill aside before it can replace that copy.

If your agent profile also has the earlier `mehscan-security` skill, select `appsectarium` for a new review. Use the earlier skill with the executable that originally prepared its review.

Use `--install-only` to install the skill and print the server configuration for manual registration. For an isolated agent profile, `--profile-home DIR` treats that directory as the user home for setup and writes the corresponding profile paths inside it.

## Configure stdio manually

For another MCP client, use the absolute path to the installed executable as the command and pass `mcp`, `stdio`, `--source-root`, and the absolute checkout path as arguments.

```sh
appsectarium mcp stdio --source-root /path/to/checkout
```

Select `appsectarium` through your host's skill discovery. The MCP tools provide evidence and status. The skill uses the CLI to plan reviews and save decisions and review memory.

| Tool | Use |
| --- | --- |
| `scan_candidates` | Scan the whole checkout or compare Git revisions with `changed_from`, an optional `target`, and `merge_base`. Use `diff_mode` with a comparison to choose `full`, `impact`, or `files`. |
| `source_excerpt` | Read a repository-relative `path` between `start_line` and `end_line`, using the CLI's bounded source reader. |
| `review_status` | Read the progress and pending checks for a review bound at startup with `--project-run FILE`. Use a project receipt for the same source root. |

Use the CLI and skill to prepare and record reviews. A server started in a terminal waits for protocol messages on standard input. Its diagnostics go to standard error. [Review CLI](review-cli.md)
