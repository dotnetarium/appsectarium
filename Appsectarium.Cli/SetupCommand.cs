using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Appsectarium.Reporting;

namespace Appsectarium;

internal static partial class Program
{
    private const string SetupServerName = "appsectarium";

    private const string SetupHelp = """
        appsectarium setup --agent codex|claude|vscode --source-root DIR [--scope user|project]
                          [--project-run FILE] [--profile-home DIR] [--check | --install-only | --update-pin] [--json]

        --scope user     Register one checkout in your agent profile (default).
        --scope project  Write a version-pinned MCP entry in the checkout's agent configuration.
        --check          Inspect the selected registration and test the MCP handshake without changing setup.
        --install-only   Install the skill and print the MCP configuration for manual registration.
        --update-pin     Allow project setup to change an existing version pin to this release.
        --project-run    Bind a saved review to a user-scoped server.
        --profile-home   Use an isolated agent profile rooted at this directory.
        --json           Print machine-readable output.
        """;

    private static int RunSetup(ReadOnlySpan<string> args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var flags = new HashSet<string>(StringComparer.Ordinal);
        if (args.IsEmpty || args is ["help" or "--help" or "-h"])
        {
            Console.WriteLine(SetupHelp);
            return 0;
        }
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (option is "--install-only" or "--check" or "--update-pin" or "--json")
            {
                if (!flags.Add(option)) throw new ArgumentException($"Duplicate argument {option}");
                continue;
            }
            if (option is not ("--agent" or "--source-root" or "--project-run" or "--profile-home" or "--scope"))
                throw new ArgumentException($"Unexpected argument {option}");
            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Missing value for {option}");
            if (!options.TryAdd(option, args[i])) throw new ArgumentException($"Duplicate argument {option}");
        }

        string agent = RequireOption(options, "--agent");
        if (agent is not ("codex" or "claude" or "vscode")) throw new ArgumentException("--agent must be codex, claude, or vscode");
        string scope = options.GetValueOrDefault("--scope", "user");
        if (scope is not ("user" or "project")) throw new ArgumentException("--scope must be user or project");
        bool workspace = scope == "project";
        bool codex = agent == "codex";
        if (workspace && options.ContainsKey("--project-run")) throw new ArgumentException("Use --scope user to bind a saved review with --project-run");
        bool installOnly = flags.Contains("--install-only"), check = flags.Contains("--check");
        if (check && installOnly) throw new ArgumentException("Choose either --check or --install-only");
        bool updatePin = flags.Contains("--update-pin");
        if (updatePin && (!workspace || check || installOnly))
            throw new ArgumentException("--update-pin requires project registration with --scope project");
        // Preserve setup's original machine output when a caller captures stdout.
        bool json = flags.Contains("--json") || installOnly || (!check && Console.IsOutputRedirected);
        var (root, project) = ResolveMcpBinding(options);
        string executable = ChangedPaths.Resolve(Environment.ProcessPath ?? throw new IOException("Cannot locate the executable"));
        string skill = PackagedSkillPath;
        if (!File.Exists(Path.Combine(skill, "SKILL.md")))
            throw new IOException("The matching skill is missing. Run setup from the complete extracted Appsectarium package.");
        ProjectReceipt.Outside(root, executable);
        ProjectReceipt.Outside(root, skill);

        string? profile = options.GetValueOrDefault("--profile-home");
        string home = Path.GetFullPath(profile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        string claudeHome = AgentHome("CLAUDE_CONFIG_DIR", ".claude");
        string copilotHome = AgentHome("COPILOT_HOME", ".copilot");
        string codexHome = AgentHome("CODEX_HOME", ".codex");
        string active = Path.Combine(agent switch
        {
            "claude" => claudeHome,
            "vscode" => copilotHome,
            _ => Path.Combine(home, ".agents")
        }, "skills", PackagedSkillName);
        string config = agent switch
        {
            _ when workspace => WorkspaceConfig(root, codex),
            "claude" when profile == null && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"))
                => Path.Combine(claudeHome, ".claude.json"),
            "claude" => Path.Combine(home, ".claude.json"),
            "vscode" => Path.Combine(copilotHome, "mcp-config.json"),
            _ => Path.Combine(codexHome, "config.toml")
        };
        string state = Path.Combine(home, ".appsectarium", "setup");
        ProjectReceipt.Outside(root, active);
        ProjectReceipt.Outside(root, state);
        if (!installOnly && !workspace) ProjectReceipt.Outside(root, config);

        string skillId = ReviewBundles.SkillBundleId(skill, legacy: true);
        string packageDigest = skillId[(skillId.IndexOf(':') + 1)..];
        string[] commandArgs = workspace ? WorkspaceArgs(Scanner.EngineVersion, codex)
            : project == null ? ["mcp", "stdio", "--source-root", root]
            : ["mcp", "stdio", "--source-root", root, "--project-run", project];
        var server = new JsonObject
        {
            ["type"] = "stdio",
            ["command"] = workspace ? SetupServerName : executable,
            ["args"] = new JsonArray(commandArgs.Select(x => (JsonNode)x).ToArray())
        };
        if (agent == "vscode" || workspace && !codex) server["tools"] = new JsonArray("*");

        var result = new JsonObject
        {
            ["agent"] = agent,
            ["scope"] = scope,
            ["source_root"] = root,
            ["server_name"] = SetupServerName,
            ["registered"] = !installOnly,
            ["config"] = config,
            ["skill"] = active,
            ["skill_root"] = skill,
            ["version"] = Scanner.EngineVersion,
            ["skill_bundle_id"] = ReviewBundles.SkillBundleId(skill),
            ["skill_package_sha256"] = packageDigest,
            ["server"] = server
        };
        if (check)
        {
            List<string> repair = [executable, "setup", "--agent", agent, "--source-root", root];
            if (workspace) repair.AddRange(["--scope", scope]);
            if (project != null) repair.AddRange(["--project-run", project]);
            if (profile != null) repair.AddRange(["--profile-home", home]);
            var target = new SetupTarget(agent, root, config, active, workspace, executable, commandArgs);
            return CheckSetup(target, result, packageDigest, repair, json);
        }

        if (workspace && !installOnly)
            VerifyWorkspacePin(config, ReadSetupEntry(config, codex, workspace: true)?.WorkspaceVersion, updatePin);

        Directory.CreateDirectory(state);
        using var setupLock = new FileStream(Path.Combine(state, "setup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        string profileKey = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(active)));
        string receipt = Path.Combine(state, profileKey + ".skill");
        Action? removeOldServers = null;
        InstallSetupSkill(skill, skillId, active, state, receipt, () =>
        {
            if (installOnly) return;
            if (!codex) RegisterJson(config, server, workspace, updatePin);
            else if (workspace) RegisterCodexWorkspace(config, updatePin);
            else removeOldServers = RegisterCodex(codexHome, executable, commandArgs);
        });
        removeOldServers?.Invoke();
        RemoveLegacySetupSkill(root, active, state);

        if (json) Console.WriteLine(result.ToJsonString(OutputContext.Default.Options));
        else
        {
            Console.WriteLine($"Configured Appsectarium {Scanner.EngineVersion} for {SetupAgentName(agent)} ({scope}).");
            Console.WriteLine($"Checkout: {root}\nConfiguration: {config}\nSkill: {active}");
            if (workspace) Console.WriteLine("Use a trusted workspace and put the pinned Appsectarium release on PATH.");
            Console.WriteLine("Start a fresh agent session to load the skill and MCP registration.");
        }
        return 0;

        string AgentHome(string variable, string fallback)
        {
            string? configured = profile == null ? Environment.GetEnvironmentVariable(variable) : null;
            return string.IsNullOrWhiteSpace(configured) ? Path.Combine(home, fallback) : Path.GetFullPath(configured);
        }
    }

    private static string SetupAgentName(string agent) => agent switch
    {
        "codex" => "Codex", "claude" => "Claude Code", _ => "VS Code Copilot"
    };

    private static bool WasArchivedBySetup(string state, string skillId, string name)
    {
        string snapshot = Path.Combine(state, "skills", skillId[(skillId.IndexOf(':') + 1)..], name);
        return ChangedPaths.Kind(snapshot) == PathKind.Directory && ReviewBundles.SkillBundleId(snapshot, legacy: true) == skillId;
    }

    private static void RemoveLegacySetupSkill(string root, string active, string state)
    {
        const string name = "mehscan-security";
        string legacy = Path.Combine(Path.GetDirectoryName(active)!, name);
        if (ChangedPaths.Kind(legacy) != PathKind.Directory || ChangedPaths.Kind(Path.Combine(legacy, "SKILL.md")) != PathKind.File)
            return;
        string id;
        try { id = ReviewBundles.SkillBundleId(legacy, legacy: true); }
        catch (InvalidDataException) { return; }
        if (!WasArchivedBySetup(state, id, name)) return;
        ProjectReceipt.Outside(root, legacy);
        Directory.Delete(legacy, recursive: true);
    }

    private static void InstallSetupSkill(string source, string skillId, string active, string state, string receipt, Action register)
    {
        var activeKind = ChangedPaths.Kind(active);
        if (activeKind is not (PathKind.Missing or PathKind.Directory))
            throw new IOException($"Skill install path is not a regular directory: {active}");
        var receiptKind = ChangedPaths.Kind(receipt);
        if (receiptKind is not (PathKind.Missing or PathKind.File))
            throw new IOException($"Expected a regular setup receipt at {receipt}");
        string? managedId = receiptKind == PathKind.File ? File.ReadAllText(receipt) : null;
        string? installedId = activeKind == PathKind.Directory ? ReviewBundles.SkillBundleId(active, legacy: true) : null;
        if (installedId != null && installedId != skillId && installedId != managedId &&
            !WasArchivedBySetup(state, installedId, PackagedSkillName))
            throw new IOException($"Found an unmanaged or edited skill at {active}. Move it aside to install the packaged skill.");

        if (installedId == skillId) register();
        else PublishSkill();
        if (managedId != skillId)
        {
            string stagedReceipt = receipt + "." + Guid.NewGuid().ToString("N");
            try
            {
                File.WriteAllText(stagedReceipt, skillId);
                File.Move(stagedReceipt, receipt, overwrite: true);
            }
            finally { File.Delete(stagedReceipt); }
        }

        void PublishSkill()
        {
            bool replace = installedId != null;
            string parent = Path.GetDirectoryName(active)!;
            Directory.CreateDirectory(parent);
            // Stage on the destination filesystem so directory moves can publish a complete tree.
            string stage = Path.Combine(parent, ".appsectarium-" + Guid.NewGuid().ToString("N"));
            string payload = Path.Combine(stage, PackagedSkillName);
            string previous = Path.Combine(stage, "previous");
            try
            {
                CopySkill(source, payload);
                if (ReviewBundles.SkillBundleId(payload, legacy: true) != skillId)
                    throw new IOException("The packaged skill changed during installation");
                if (replace)
                {
                    if (ChangedPaths.Kind(active) != PathKind.Directory ||
                        ReviewBundles.SkillBundleId(active, legacy: true) != installedId)
                        throw new IOException($"The installed skill changed during setup: {active}");
                    Directory.Move(active, previous);
                }
                try { Directory.Move(payload, active); }
                catch
                {
                    if (replace) Directory.Move(previous, active);
                    throw;
                }
                try { register(); }
                catch
                {
                    Directory.Move(active, payload);
                    if (replace) Directory.Move(previous, active);
                    throw;
                }
                if (replace) Directory.Delete(previous, recursive: true);
            }
            finally
            {
                if (!Directory.Exists(previous)) Directory.Delete(stage, recursive: true);
            }
        }
    }

    private static void CopySkill(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (string path in Directory.EnumerateFileSystemEntries(source))
        {
            string name = Path.GetFileName(path);
            if (name is ".git" or "__pycache__") continue;
            string target = Path.Combine(destination, name);
            switch (ChangedPaths.Kind(path))
            {
                case PathKind.Directory: CopySkill(path, target); break;
                case PathKind.File: File.Copy(path, target); break;
                default: throw new IOException($"Skill package requires regular files and directories: {path}");
            }
        }
    }

    private static bool IsSetupServer(JsonNode? entry)
    {
        if (entry is not JsonObject server || server["type"] is not JsonValue type ||
            !type.TryGetValue<string>(out var transport) || transport != "stdio" ||
            server["command"] is not JsonValue commandValue || !commandValue.TryGetValue<string>(out var command) ||
            !Path.IsPathFullyQualified(command) ||
            Path.GetFileName(command) is not ("appsectarium" or "appsectarium.exe") ||
            server["args"] is not JsonArray args || args.Any(item => item is not JsonValue value || !value.TryGetValue<string>(out _)))
            return false;
        return args.Select(item => item!.GetValue<string>()).ToArray() switch
        {
            ["mcp", "stdio", "--source-root", var root] => Path.IsPathFullyQualified(root),
            ["mcp", "stdio", "--source-root", var root, "--project-run", var project] =>
                Path.IsPathFullyQualified(root) && Path.IsPathFullyQualified(project),
            _ => false
        };
    }

    private static bool IsLegacySetupServer(string name, JsonNode? entry)
    {
        const string prefix = "appsectarium-";
        return name.StartsWith(prefix, StringComparison.Ordinal) && name.Length == prefix.Length + 16 &&
            !name.AsSpan(prefix.Length).ContainsAnyExcept("0123456789abcdef") && IsSetupServer(entry);
    }

    private static string? ReadSetupConfig(string path)
    {
        var kind = ChangedPaths.Kind(path);
        if (kind is not (PathKind.Missing or PathKind.File))
            throw new IOException($"Expected a regular agent configuration file at {path}");
        return kind == PathKind.File ? File.ReadAllText(path) : null;
    }

    private static void RegisterJson(string path, JsonObject server, bool workspace, bool updatePin)
    {
        string? previous = ReadSetupConfig(path);
        var config = previous == null ? new JsonObject()
            : JsonNode.Parse(previous) as JsonObject ?? throw new InvalidDataException($"Expected a JSON object in {path}");
        if (config["mcpServers"] == null) config["mcpServers"] = new JsonObject();
        var servers = config["mcpServers"] as JsonObject ?? throw new InvalidDataException($"Expected a mcpServers object in {path}");
        bool changed = false;
        if (servers.TryGetPropertyValue(SetupServerName, out var current))
        {
            string? version = workspace ? JsonWorkspaceVersion(current) : null;
            if (workspace ? version == null : !IsSetupServer(current))
                throw new IOException($"An unrelated MCP entry uses the name {SetupServerName} in {path}");
            VerifyWorkspacePin(path, version, updatePin);
            foreach (string field in new[] { "type", "command", "args" })
            {
                var value = server[field];
                if (JsonNode.DeepEquals(current![field], value)) continue;
                current[field] = value?.DeepClone();
                changed = true;
            }
        }
        else
        {
            servers.Add(SetupServerName, server.DeepClone());
            changed = true;
        }
        if (!workspace)
            foreach (var (name, _) in servers.Where(entry => IsLegacySetupServer(entry.Key, entry.Value)).ToArray())
                changed |= servers.Remove(name);
        if (changed) WriteSetupConfig(path, previous, config.ToJsonString(OutputContext.Default.Options) + Environment.NewLine);
    }

    private static void WriteSetupConfig(string path, string? previous, string updated)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = previous == null ? UnixFileMode.UserRead | UnixFileMode.UserWrite : File.GetUnixFileMode(path);
            using (var writer = new StreamWriter(new FileStream(stage, options)))
                writer.Write(updated);
            if ((previous == null && ChangedPaths.Kind(path) != PathKind.Missing)
                || (previous != null && (ChangedPaths.Kind(path) != PathKind.File || File.ReadAllText(path) != previous)))
                throw new IOException($"Agent configuration changed during setup. Retry setup for {path}");
            File.Move(stage, path, overwrite: previous != null);
        }
        finally { File.Delete(stage); }
    }

    private static Action RegisterCodex(string home, string executable, string[] args)
    {
        Directory.CreateDirectory(home);
        var servers = JsonNode.Parse(Codex("mcp", "list", "--json"))!.AsArray();
        var existing = servers.FirstOrDefault(entry => entry?["name"]?.GetValue<string>() == SetupServerName);
        var current = existing?["transport"];
        if (existing != null && !IsSetupServer(current))
            throw new IOException($"An unrelated MCP entry uses the name {SetupServerName} in {home}");
        var expectedArgs = new JsonArray(args.Select(arg => (JsonNode)arg).ToArray());
        if (current?["command"]?.GetValue<string>() != executable || !JsonNode.DeepEquals(current?["args"], expectedArgs))
            _ = Codex(["mcp", "add", SetupServerName, "--", executable, ..args]);

        return () =>
        {
            foreach (var entry in servers)
            {
                if (entry?["name"]?.GetValue<string>() is { } name && IsLegacySetupServer(name, entry["transport"]))
                    _ = Codex("mcp", "remove", name);
            }
        };

        string Codex(params string[] arguments)
        {
            var info = new ProcessStartInfo("codex")
            {
                UseShellExecute = false,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            info.Environment["CODEX_HOME"] = home;
            foreach (string argument in arguments) info.ArgumentList.Add(argument);
            Process process;
            try { process = Process.Start(info) ?? throw new IOException("Could not start Codex"); }
            catch (Win32Exception error) { throw new IOException("Could not start Codex. Put the Codex executable on PATH or use --install-only.", error); }
            using (process)
            {
                process.StandardInput.Close();
                var output = process.StandardOutput.ReadToEndAsync();
                var error = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(30_000))
                {
                    process.Kill(entireProcessTree: true);
                    throw new IOException("Codex MCP registration timed out");
                }
                if (process.ExitCode != 0) throw new IOException($"Codex MCP configuration failed: {error.GetAwaiter().GetResult().Trim()}");
                return output.GetAwaiter().GetResult();
            }
        }
    }
}
