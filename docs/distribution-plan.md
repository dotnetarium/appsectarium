# Appsectarium distribution and agent integration

Appsectarium runs where the source checkout lives. Local developer agents use the installed executable and its matching skill. CI and hosted PR workers use the same release payload against a pinned checkout. The scanner, CLI, and MCP tools use the same review contracts.

## Milestone 1. Local MCP over stdio

Add `appsectarium mcp stdio --source-root DIR` for a local MCP host. Start with candidate scans, a bounded source lookup, and status for a saved review supplied at startup. Keep plan creation, decisions, and retention in the existing CLI workflow while the MCP surface is being exercised.

Done when the extracted Native AOT binary completes MCP initialization, lists its tools, and serves all three tools. Check candidate, source, and status results against their CLI equivalents. Exercise changed files, an out-of-scope source path, a malformed request, and shutdown without stray output on stdout. Connect Codex, Claude Code, and VS Code to the validated binary before advertising support for each host.

## Milestone 2. Install the matching skill and register the agent

Use one skill tree for the release ZIP, NuGet payload, and explicit setup command. Keep the full reference and script tree. Resolve links within the installed tree or point them to versioned companion documentation. Keep the skill and executable outside the source tree under review.

Add `appsectarium setup --agent` with the supported agent names. Setup installs one current skill and registers one current executable per profile. Store review data outside the install directory. MCP skill discovery can use the same tree on hosts that negotiate the Skills extension.

The local server exposes that same tree through SEP-2640. The host discovers the skill by its metadata, then requests the instructions and references on demand. The package smoke test checks the manifest against every shipped skill file, fetches the instructions and selected references, and checks CLI parity for the MCP tools with a client that uses the local skill. [Local MCP](local-mcp.md)

The setup command uses the Codex CLI and writes the native user configuration for Claude Code and the Copilot harness in VS Code. The archive contains the skill's linked guides so a copied skill can open them offline. The extracted-package test checks the copied files, reference links, stable registration across upgrades, and discovery of the updated skill after restarting MCP. [Agent setup](local-mcp.md)

Codex, Claude Code, and the VS Code Copilot harness can also use workspace registrations pinned to an Appsectarium version. Claude Code and VS Code share `.mcp.json`. `setup --check` inspects the requested registration and tests its MCP handshake. The Codex onboarding plugin helps users install a matching release and verify setup. The release remains the source of the review skill. [Project setup and plugin pilot](local-mcp.md#choose-where-to-register-mcp)

Done when setup works on clean profiles for the three agents and an upgrade leaves one current registration. Start a fresh attempt with the updated runtime and verify that prior review history and applicable facts remain available. Exercise a Value review and open its follow-up and audit references from the installed skill.

## Milestone 3. Publish ZIP and NuGet releases

Build each Native AOT runtime identifier once. Use the same executable, native libraries, catalog, and skill for the per-platform ZIPs and the single `appsectarium` NuGet tool. The .NET installer selects the native entry point for its platform. Include Appsectarium's Apache license and upstream notices in both channels. Keep debug symbols in separate Actions artifacts.

Done when Linux x64, Windows x64, Intel macOS, and Apple Silicon each install both ways and pass the MCP and skill checks. Compare the executable and skill digests and catalog revision per platform. Verify NuGet installation from a clean cache and restore from a pinned tool manifest. Test archives from the release tag before publishing them.

The bundle job verifies the archive checksums and compares every packaged file with the corresponding ZIP. Linux, Windows, and Intel macOS install the bundle from a local feed and check a pinned tool install, a one-off invocation, a clean manifest restore, and local MCP. The Apple Silicon ZIP and tool tests run on demand through **Build and test** with `verify_apple_silicon` enabled. [Installation guide](dotnet-preview.md)

The tests for both installs also exercise review persistence. They reconnect after an MCP restart, retry an interrupted write, and restore a review case in fresh checkouts. The restored case carries both threat model revisions, a source fact, and a SARIF lead mapped to a source question. A source edit reopens the affected model check and keeps the answer supported by unchanged evidence. [Review memory](review-memory.md)

Appsectarium uses the same NuGet publishing account as Dotnetarium. Create the `nuget-publish` environment in `dotnetarium/appsectarium`, then add a trusted publishing policy on NuGet.org using the settings below. The login action exchanges the GitHub Actions OIDC token for a short-lived NuGet API key. [Dotnetarium publishing workflow](https://github.com/dotnetarium/dotnetarium/blob/main/.github/workflows/publish.yml) · [NuGet Trusted Publishing](https://learn.microsoft.com/nuget/nuget-org/trusted-publishing)

| Policy field | Value |
| --- | --- |
| NuGet login | `dbalikhin` |
| Repository owner and name | `dotnetarium/appsectarium` |
| Workflow file | `publish.yml` |
| Environment | `nuget-publish` |

Allow publishing new versions of `appsectarium`. A policy with the `appsectarium*` pattern also covers it. The `nuget-publish` environment allows deployments from version tags.

PR builds, branch pushes, and manual runs of **Build and test** produce preview artifacts. To publish, create a version tag from the merged release commit and publish a GitHub release for that tag. The version must match `appsectarium --version`.

**Publish Appsectarium** builds from the release tag and attaches the platform ZIPs, rule catalog, and single NuGet bundle with SHA-256 checksums. It attests those artifacts, checks the bundle checksum before upload, and finishes once the NuGet push succeeds. The public feed can take additional time to serve the package.

## Milestone 4. CI and hosted PR reviews

Use the Linux release payload in a digest-pinned worker image. Add a reusable workflow that scans a pinned PR base and head and publishes the review against its head commit. A GitHub App webhook and remote MCP can submit work to that same worker and retrieve its saved results.

Done when a local review can be followed by a CI review of the pushed revision, followed by an agent opening the CI result and retrieving the evidence behind an unanswered check. Record the source revision, scanner digest, skill digest, and catalog revision throughout. Check that a superseded PR head retains its review history and the current check points to the current head.
