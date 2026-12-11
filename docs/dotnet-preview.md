# Install Appsectarium

## Download a ZIP

1. Choose the ZIP for Linux x64, Windows x64, Intel macOS, or Apple Silicon. Download a versioned build from GitHub Releases or a preview from a successful **Build and test** run. [GitHub Releases](https://github.com/dotnetarium/appsectarium/releases) · [Build and test](https://github.com/dotnetarium/appsectarium/actions/workflows/build-and-test.yml)
2. Extract the archive. For a preview artifact, extract the inner release ZIP too. Keep the filesystem and SQLite libraries beside the executable.
3. Run `./appsectarium --version` on Linux or macOS, or `.\appsectarium.exe --version` in PowerShell. On Linux or macOS, use `chmod +x appsectarium` if your extractor cleared the executable bit. Call the executable by its full path or add its directory to PATH.

Install Git for Git-based scans. Python 3.11 or later is needed for the optional standalone review worker.

## Install from NuGet

Use the .NET 10 SDK or later on a supported platform. Substitute the released version for `VERSION`.

```sh
dotnet tool install --global appsectarium --version VERSION
appsectarium --version
```

Use a local tool manifest to pin the version for a repository or CI job. Create the manifest once and commit it with the repository.

```sh
dotnet new tool-manifest
dotnet tool install appsectarium --version VERSION
dotnet tool restore
dotnet tool run appsectarium -- scan . --format candidates
```

For a one-off run, use `dnx appsectarium@VERSION --yes -- --version`. Use a permanent install for agent setup. [Set up a local agent](local-mcp.md) · [Install and use .NET local tools](https://learn.microsoft.com/dotnet/core/tools/local-tools-how-to-use)

The single tool package contains all four native builds. The .NET installer selects the executable for your platform. Use the per-platform ZIP for a smaller download.

For project setup on Windows, use the native executable from the ZIP on PATH. For any host, run `appsectarium setup --help` to check which setup options your installed build supports. [First review with an agent](local-mcp.md#run-your-first-review)

To install from the GitHub release bundle or a preview, put `appsectarium.VERSION.nupkg` in a directory and add `--source DIR` to the install command. CI uploads the preview as the `appsectarium-dotnet-tool` artifact.

## Update Appsectarium

For a global NuGet installation, run `dotnet tool update --global appsectarium`. For a tool path, update with the same `--tool-path`. For a ZIP, replace the installation directory with the complete new archive contents. Run `appsectarium --version` and check the version pinned in any project registrations. Follow the setup steps for your scope, then restart the agent session. [Update the agent](local-mcp.md#update-the-agent)

## Check the archive

Compare the ZIP with its companion SHA-256 file before extracting it. On Linux run `sha256sum --check FILE.zip.sha256`. On macOS run `shasum -a 256 -c FILE.zip.sha256`. On Windows run `Get-FileHash -Algorithm SHA256 -LiteralPath FILE.zip` and compare the result with the published digest.

For a tagged ZIP with an attestation, verify the tag and signing workflow with GitHub CLI. Substitute the archive name and release version.

```sh
gh attestation verify FILE.zip --repo dotnetarium/appsectarium \
  --signer-workflow dotnetarium/appsectarium/.github/workflows/publish.yml \
  --source-ref refs/tags/vVERSION --deny-self-hosted-runners
```

For `v1.0.0`, replace `publish.yml` with `build-and-test.yml` in the signer workflow.

## Use a separate rule catalog

Appsectarium ships with a built-in catalog. To use a standalone update, download `rule-catalog.zip` and its checksum from GitHub Releases or the **appsectarium-rule-catalog** build artifact. Check the digest and run `appsectarium --catalog PATH catalog verify`. Set `APPSECTARIUM_CATALOG` to the absolute ZIP path before launching the review skill or worker so its scanner calls use that revision. Rebuild saved inventories after switching catalog revisions. [Catalog authoring and compatibility](https://github.com/dotnetarium/appsectarium/blob/main/docs/rule-catalog.md)

The public installers in the standalone Mehscan repository follow that repository's release and provenance policy. Use an Appsectarium package for the .NET build.
