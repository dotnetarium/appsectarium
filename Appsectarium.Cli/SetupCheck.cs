using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Appsectarium.Reporting;

namespace Appsectarium;

internal static partial class Program
{
    private sealed record SetupTarget(string Agent, string Root, string Config, string Skill, bool Workspace, string Executable, string[] Args);
    private sealed record SetupEntry(string? Command, string[]? Args, bool Enabled, string? WorkspaceVersion = null);

    private static int CheckSetup(SetupTarget target, JsonObject result, string packageDigest, List<string> repair, bool json)
    {
        var issues = new List<string>();
        SetupEntry? entry = null;
        try { entry = ReadSetupEntry(target.Config, target.Agent == "codex", target.Workspace); }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or JsonException)
        {
            issues.Add($"Could not read the registration: {error.Message}");
        }
        if (entry == null && issues.Count == 0) issues.Add("The MCP server has not been registered in this configuration.");

        string? workspaceVersion = entry?.WorkspaceVersion;
        bool pinMismatch = workspaceVersion != null && workspaceVersion != Scanner.EngineVersion;
        string? registeredRoot = null, command = null;
        string[]? registeredArgs = entry?.Args;
        if (entry != null)
        {
            if (!entry.Enabled) issues.Add("The MCP server is disabled in the agent configuration.");
            else if (target.Workspace)
            {
                if (workspaceVersion == null) issues.Add("The workspace has a custom Appsectarium MCP entry.");
                else
                {
                    registeredRoot = target.Root;
                    if (pinMismatch)
                        issues.Add($"The workspace pins Appsectarium {workspaceVersion}. Run setup with that release to keep the pin.");
                    else if ((command = FindWorkspaceLauncher()) == null)
                        issues.Add($"Put the native Appsectarium executable on PATH, for example from {Path.GetDirectoryName(target.Executable)}.");
                }
            }
            else if (registeredArgs is ["mcp", "stdio", "--source-root", var root, ..] && Path.IsPathFullyQualified(root))
            {
                registeredRoot = root;
                // A general setup check accepts an existing saved review on the same checkout.
                bool sameBinding = registeredArgs.SequenceEqual(target.Args) || target.Args.Length == 4 &&
                    registeredArgs is [_, _, _, _, "--project-run", var project] && Path.IsPathFullyQualified(project) && root == target.Root;
                if (!sameBinding) issues.Add($"The MCP server is bound to {root} or a different saved review.");
                if (entry.Command != target.Executable)
                    issues.Add(entry.Command != null && File.Exists(entry.Command)
                        ? $"The registration points to a different executable at {entry.Command}."
                        : $"The registered executable is missing at {entry.Command ?? "the configured path"}.");
                else if (sameBinding) command = target.Executable;
            }
            else issues.Add("The agent has a custom Appsectarium MCP entry.");
        }

        bool installedSkillMatches = false;
        try
        {
            if (ChangedPaths.Kind(target.Skill) == PathKind.Directory && File.Exists(Path.Combine(target.Skill, "SKILL.md")))
                installedSkillMatches = ReviewBundles.SkillBundleId(target.Skill, legacy: true).EndsWith(":" + packageDigest, StringComparison.Ordinal);
            if (!installedSkillMatches) issues.Add("The installed skill is missing or differs from the skill bundled with this release.");
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            issues.Add($"Could not read the installed skill: {error.Message}");
        }

        string handshake = "skipped";
        bool servedSkillMatches = false;
        if (command != null && registeredArgs != null)
        {
            handshake = "failed";
            try
            {
                ProjectReceipt.Outside(target.Root, command);
                (string version, string instructions) = ProbeSetupMcp(command, registeredArgs, target.Root);
                handshake = "passed";
                servedSkillMatches = instructions.Contains(McpPackageDigestLine(packageDigest), StringComparison.Ordinal);
                if (version != Scanner.EngineVersion) issues.Add($"MCP is serving Appsectarium {version}, expected {Scanner.EngineVersion}.");
                if (!instructions.Split('\n').Contains(McpCheckoutLine(target.Root), StringComparer.Ordinal))
                    issues.Add("The MCP server did not confirm the expected checkout.");
                if (!servedSkillMatches) issues.Add("MCP is serving a skill that differs from the skill bundled with this release.");
            }
            catch (Exception error) when (error is Win32Exception or IOException or InvalidDataException or UnauthorizedAccessException or JsonException or OperationCanceledException)
            {
                issues.Add($"Could not initialize the registered MCP executable: {error.Message}");
            }
        }

        bool ready = issues.Count == 0;
        string? repairCommand = !ready && !pinMismatch ? FormatSetupCommand(repair) : null;
        string? updatePinCommand = pinMismatch ? FormatSetupCommand(repair.Append("--update-pin")) : null;
        if (json)
        {
            result["registered"] = entry != null;
            result["registered_source_root"] = registeredRoot;
            result["registered_command"] = entry?.Command;
            result["workspace_version"] = workspaceVersion;
            result["mcp_connected"] = handshake == "passed";
            result["installed_skill_matches"] = installedSkillMatches;
            result["served_skill_matches"] = servedSkillMatches;
            result["ready"] = ready;
            result["issues"] = new JsonArray(issues.Select(issue => (JsonNode)issue).ToArray());
            result["repair_command"] = repairCommand;
            result["update_pin_command"] = updatePinCommand;
            Console.WriteLine(result.ToJsonString(OutputContext.Default.Options));
        }
        else
        {
            Console.WriteLine($"Appsectarium {Scanner.EngineVersion} for {SetupAgentName(target.Agent)}: {(ready ? "ready" : "setup needs attention")}");
            Console.WriteLine($"Checkout: {target.Root}\nRegistered checkout: {registeredRoot ?? "unavailable"}\nConfiguration: {target.Config}");
            Console.WriteLine($"MCP handshake: {handshake}");
            Console.WriteLine($"Skill: {target.Skill} ({(installedSkillMatches ? "matches this release" : "missing or different")})");
            foreach (string issue in issues) Console.WriteLine($"- {issue}");
            if (repairCommand != null) Console.WriteLine($"Run setup again: {repairCommand}");
            if (updatePinCommand != null) Console.WriteLine($"To change the workspace pin to {Scanner.EngineVersion}: {updatePinCommand}");
        }
        return ready ? 0 : 2;
    }

    private static SetupEntry? ReadSetupEntry(string path, bool codex, bool workspace)
    {
        string? text = ReadSetupConfig(path);
        if (text == null) return null;
        if (codex)
        {
            var entry = ReadCodexEntry(text, path);
            if (entry == null) return null;
            entry.TryGetValue("command", out var command);
            entry.TryGetValue("enabled", out var enabled);
            return new(command as string, CodexEntryArgs(entry), enabled is not false, workspace ? CodexWorkspaceVersion(entry) : null);
        }
        var obj = JsonNode.Parse(text) as JsonObject ?? throw new InvalidDataException("Expected a JSON object");
        var servers = obj["mcpServers"] as JsonObject;
        if (servers == null && obj["mcpServers"] != null) throw new InvalidDataException("Expected an mcpServers object");
        if (servers == null || !servers.TryGetPropertyValue(SetupServerName, out var server)) return null;
        if (server is not JsonObject item || (!workspace && !IsSetupServer(item))) return new(null, null, true);
        return new(SetupJsonText(item["command"]), SetupJsonStrings(item["args"]),
            item["enabled"] is not JsonValue value || !value.TryGetValue<bool>(out var enabledValue) || enabledValue,
            workspace ? JsonWorkspaceVersion(item) : null);
    }

    private static string? FindWorkspaceLauncher()
    {
        string file = OperatingSystem.IsWindows() ? "appsectarium.exe" : SetupServerName;
        string path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (string directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!Path.IsPathFullyQualified(directory)) continue;
            string executable = Path.Combine(directory, file);
            if (!File.Exists(executable)) continue;
            const UnixFileMode execute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
            if (OperatingSystem.IsWindows() || (File.GetUnixFileMode(executable) & execute) != 0)
                return ChangedPaths.Resolve(executable);
        }
        return null;
    }

    private static (string Version, string Instructions) ProbeSetupMcp(string command, string[] args, string root)
    {
        var start = new ProcessStartInfo(command)
        {
            UseShellExecute = false, WorkingDirectory = root,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false), StandardOutputEncoding = Encoding.UTF8
        };
        foreach (string arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new IOException("Could not start MCP");
        var diagnostics = process.StandardError.ReadToEndAsync();
        try
        {
            process.StandardInput.WriteLine("""
                {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-11-25","capabilities":{},"clientInfo":{"name":"appsectarium-setup-check","version":"1"}}}
                """);
            process.StandardInput.Flush();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            string? line;
            try { line = process.StandardOutput.ReadLineAsync(timeout.Token).AsTask().GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { throw new IOException("MCP initialization timed out"); }
            if (line == null)
            {
                string message = diagnostics.Wait(500) ? diagnostics.Result.Trim() : "";
                throw new IOException(message.Length == 0 ? "MCP exited before replying" : message);
            }
            var response = JsonNode.Parse(line) as JsonObject;
            if (response?["result"] is not JsonObject initialization || initialization["serverInfo"] is not JsonObject info ||
                info["name"] is not JsonValue name || !name.TryGetValue<string>(out var serverName) || serverName != SetupServerName ||
                info["version"] is not JsonValue version || !version.TryGetValue<string>(out var versionText) ||
                initialization["instructions"] is not JsonValue instructions || !instructions.TryGetValue<string>(out var text))
                throw new IOException("The executable did not return an Appsectarium MCP initialization response");
            return (versionText, text);
        }
        finally
        {
            process.StandardInput.Close();
            if (!process.WaitForExit(500)) process.Kill(entireProcessTree: true);
        }
    }

    private static string FormatSetupCommand(IEnumerable<string> args) => OperatingSystem.IsWindows()
        ? "& " + string.Join(' ', args.Select(arg => "'" + arg.Replace("'", "''", StringComparison.Ordinal) + "'"))
        : string.Join(' ', args.Select(arg => "'" + arg.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'"));
}
