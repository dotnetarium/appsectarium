# Connect Appsectarium to a local agent

The Appsectarium skill guides the review. The local Model Context Protocol (MCP) server provides read-only operations for the bound checkout. The skill uses the same executable through the CLI to plan and save a review.

## Run your first review

Install Appsectarium from NuGet or extract the complete ZIP outside the checkout. Run `appsectarium --version`, then `appsectarium setup --help` to see which options your build supports. Run setup from the checkout you want to review. If you invoke the Windows ZIP directly, use the full `appsectarium.exe` path. [Installation guide](dotnet-preview.md)

| Agent | Run from your checkout | Activate in a fresh session |
| --- | --- | --- |
| Codex | `appsectarium setup --agent codex --source-root . --scope project` | Open the trusted workspace and select `$appsectarium`. |
| Claude Code | `appsectarium setup --agent claude --source-root . --scope project` | Approve the workspace server when prompted, then select `/appsectarium`. |
| VS Code | `appsectarium setup --agent vscode --source-root . --scope project` | Open the configured folder in the Copilot harness and select the installed `appsectarium` skill. |

For builds that list `--check`, repeat your setup command with that option before opening the session. It tests the local MCP handshake and verifies the checkout, version, and skill package. A failing check exits with status 2 and explains how to repair the setup or update the workspace pin. Add `--json` for automation. Omit `--scope project` on builds that predate project setup.

> Use Appsectarium for a static Standard review of my local changes against HEAD. Verify the controls from source and supplied evidence, and save the review and a Markdown report.

Choose Fast or Full to change how much work the agent takes from the same queue. Standard is the default. Each preset saves its decisions in persistent local memory unless you request temporary memory. Expect a Markdown report path and a close receipt, cited decisions, pending verification, and unassessed work with the first check to resume. Changed paths are accounted for even with zero scanner leads. [Static review scope](review-effort.md#static-review-scope) · [Effort and stopping rules](review-effort.md) · [Resume a saved review](review-memory.md)

## Choose where to register MCP

**Project setup** writes `.codex/config.toml` for Codex and a shared `.mcp.json` for Claude Code and the VS Code Copilot harness. Both files register the `appsectarium` command on PATH and pin an exact version. Set up the checkout root, then open it as a trusted workspace. The server reports the checkout it resolves at startup. On Windows, put the directory containing the native `appsectarium.exe` from the ZIP on PATH. Review the configuration diff before sharing it with your team. Teammates install the pinned version and run setup for their agent to install the matching skill. For a team using both Claude Code and VS Code, both commands share the same server entry and install the skill in their respective profiles. [Codex MCP](https://developers.openai.com/codex/mcp) · [Claude Code scopes](https://code.claude.com/docs/en/mcp#project-scope) · [VS Code workspace configuration](https://code.visualstudio.com/docs/agents/reference/mcp-configuration#_configuration-file)

**User setup** is the default. It keeps one `appsectarium` server per agent profile. Rerun setup when changing checkouts. Use `--project-run FILE` at this scope to add `review_status` for that saved review.

| Agent | User configuration | Installed skill |
| --- | --- | --- |
| Codex | `~/.codex/config.toml`, using the Codex CLI on PATH | `~/.agents/skills/appsectarium` |
| Claude Code | `~/.claude.json` | `~/.claude/skills/appsectarium` |
| VS Code Copilot | `~/.copilot/mcp-config.json` | `~/.copilot/skills/appsectarium` |

A profile has one managed filesystem skill. If your workspaces pin different releases, install the matching skill before switching between them and run `--check`. If a workspace also has a separate copy of the same skill, select the intended skill by its file in Codex. Use `--install-only` to install the skill and print the configuration for manual registration. `--profile-home DIR` sets up or checks an isolated agent profile. [Claude Code MCP](https://code.claude.com/docs/en/mcp) · [VS Code MCP](https://code.visualstudio.com/docs/agents/reference/mcp-configuration) · [Codex activation tests](https://github.com/dotnetarium/appsectarium/blob/main/tests/README.md#codex-skill-activation)

### Try the Codex onboarding plugin

From a checkout of Appsectarium that includes the pilot, register its marketplace and install the onboarding skill.

```sh
codex plugin marketplace add /path/to/appsectarium
codex plugin add appsectarium-onboarding@dotnetarium
```

Start a fresh Codex session in the checkout you want to review and select `$appsectarium-onboarding:appsectarium-setup`. The plugin guides installation and verification. Select `$appsectarium` from your matching scanner release to run the review. [Codex plugins](https://developers.openai.com/codex/plugins)

### Update the agent

For a user registration, update the NuGet tool or replace the complete ZIP. Rerun setup from the updated executable and run `--check`. Restart MCP and start a fresh agent session. [Update Appsectarium](dotnet-preview.md)

For a project registration, install the release pinned in the checkout to keep using it. To change the shared version, run project setup from the desired release with `--update-pin`. For example, from the checkout root run `appsectarium setup --agent codex --source-root . --scope project --update-pin`. Review the configuration diff, run `--check` with the new release, and share the version change with your team. Teammates can install the new release and rerun ordinary setup.

`setup --check --json` reports the loaded configuration, the registered checkout when known, `workspace_version` for a managed project pin, the result of the handshake, and whether the installed and served skill packages match the CLI. If the pin differs, `update_pin_command` shows the command for an intentional pin change. `setup --json` includes `skill_package_sha256` for all bundled skill files and `skill_bundle_id` for runtime-bound reviews.

Setup asks you to move an edited or independently installed skill aside before it can replace that copy. If a workspace provides its own Appsectarium skill or MCP configuration, update that copy or switch the workspace to the managed one.

To reconnect to a saved review, start MCP with the same `--project-run FILE` and keep the journal and database it points to. `review_status` reads the latest saved progress on each call, including after a restart. Continue recording work with the CLI using the saved project and claim. [Review memory](review-memory.md)

If the CLI is interrupted while saving a checkpoint, status reports the last committed progress. Retry the original checkpoint with the same input and operation key. The retry can recover a partially written journal entry and reuse the model revision already saved in the database.

If an unfinished plan was bound to a previous runtime, claim a fresh attempt with the updated version. Keep the same repository key, stream, and deployment so the new plan can load applicable facts and model checks. The earlier attempt and its decisions stay readable in review history. [Start a new attempt after an update](review-cli.md#start-a-new-attempt-after-an-update)

## Load skills through MCP

On hosts that support Skills over MCP, the server advertises the bundled `appsectarium` skill, its description, and file digests. The host fetches instructions and references as needed. In the VS Code Copilot harness, enable `chat.agentHost.mcpSkills.enabled`, start a new session, and select `/appsectarium:appsectarium`. The host asks for approval before loading the skill. The setting is experimental and off by default. [Skills over MCP specification](https://modelcontextprotocol.io/seps/2640-skills-extension) · [VS Code Skills over MCP](https://code.visualstudio.com/docs/agent-customization/agent-skills#_use-skills-from-an-mcp-server)

## Configure stdio manually

For another MCP client, use the absolute path to the installed executable as the command and pass `mcp`, `stdio`, `--source-root`, and the absolute checkout path as arguments.

```sh
appsectarium mcp stdio --source-root /path/to/checkout
```

Select the bundled filesystem skill or use Skills over MCP on a supported host. The MCP tools provide evidence and status.

| Tool | Use |
| --- | --- |
| `scan_candidates` | Scan the whole checkout or compare Git revisions with `changed_from`, an optional `target`, and `merge_base`. Use `diff_mode` with a comparison to choose `full`, `impact`, or `files`. |
| `source_excerpt` | Read a repository-relative `path` between `start_line` and `end_line`, using the CLI's bounded source reader. |
| `review_status` | Read the progress and pending checks for a review bound at startup with `--project-run FILE`. Use a project receipt for the same source root. |

Use the CLI and skill to prepare and record reviews. A server started in a terminal waits for protocol messages on standard input. Its diagnostics go to standard error. [Review CLI](review-cli.md)
