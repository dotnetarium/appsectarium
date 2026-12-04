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
    private static void RunSetup(ReadOnlySpan<string> args)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        bool installOnly = false;
        if (args.IsEmpty || args is ["--help" or "-h"])
        {
            Console.WriteLine(Help);
            return;
        }
        for (int i = 0; i < args.Length; i++)
        {
            string option = args[i];
            if (option == "--install-only" && !installOnly) { installOnly = true; continue; }
            if (option is not ("--agent" or "--source-root" or "--project-run" or "--profile-home"))
                throw new ArgumentException($"Unexpected argument {option}");
            if (++i == args.Length || string.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException($"Missing value for {option}");
            if (!options.TryAdd(option, args[i])) throw new ArgumentException($"Duplicate argument {option}");
        }

        string agent = RequireOption(options, "--agent");
        if (agent is not ("codex" or "claude" or "vscode")) throw new ArgumentException("--agent must be codex, claude, or vscode");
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
            "claude" when profile == null && !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"))
                => Path.Combine(claudeHome, ".claude.json"),
            "claude" => Path.Combine(home, ".claude.json"),
            "vscode" => Path.Combine(copilotHome, "mcp-config.json"),
            _ => Path.Combine(codexHome, "config.toml")
        };
        string state = Path.Combine(home, ".appsectarium", "setup");
        ProjectReceipt.Outside(root, active);
        ProjectReceipt.Outside(root, state);
        if (!installOnly) ProjectReceipt.Outside(root, config);

        string skillId = ReviewBundles.SkillBundleId(skill, legacy: true);
        string snapshot = SkillSnapshot(state, skillId);
        string[] commandArgs = project == null ? ["mcp", "stdio", "--source-root", root]
            : ["mcp", "stdio", "--source-root", root, "--project-run", project];
        string key = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(
            string.Join('\0', new[] { executable, skillId }.Concat(commandArgs)))));
        string name = $"appsectarium-{key[..16]}";
        var server = new JsonObject
        {
            ["type"] = "stdio",
            ["command"] = executable,
            ["args"] = new JsonArray(commandArgs.Select(x => (JsonNode)x).ToArray())
        };
        if (agent == "vscode") server["tools"] = new JsonArray("*");

        Directory.CreateDirectory(state);
        using var setupLock = new FileStream(Path.Combine(state, "setup.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        InstallSetupSkill(skill, skillId, active, state, snapshot);
        if (!installOnly)
        {
            if (agent == "codex") RegisterCodex(codexHome, name, executable, commandArgs);
            else RegisterJson(config, name, server);
        }

        Console.WriteLine(new JsonObject
        {
            ["agent"] = agent,
            ["server_name"] = name,
            ["registered"] = !installOnly,
            ["config"] = config,
            ["skill"] = active,
            ["skill_root"] = skill,
            ["archived_skill"] = snapshot,
            ["server"] = server
        }.ToJsonString(OutputContext.Default.Options));

        string AgentHome(string variable, string fallback)
        {
            string? configured = profile == null ? Environment.GetEnvironmentVariable(variable) : null;
            return string.IsNullOrWhiteSpace(configured) ? Path.Combine(home, fallback) : Path.GetFullPath(configured);
        }
    }

    private static string SkillSnapshot(string state, string skillId) =>
        Path.Combine(state, "skills", skillId[(skillId.IndexOf(':') + 1)..], PackagedSkillName);

    private static void InstallSetupSkill(string source, string skillId, string active, string state, string snapshot)
    {
        var activeKind = ChangedPaths.Kind(active);
        if (activeKind is not (PathKind.Missing or PathKind.Directory))
            throw new IOException($"Skill install path is not a regular directory: {active}");
        string? installedId = activeKind == PathKind.Directory ? ReviewBundles.SkillBundleId(active, legacy: true) : null;
        if (installedId != null && installedId != skillId)
        {
            string previous = SkillSnapshot(state, installedId);
            if (ChangedPaths.Kind(previous) != PathKind.Directory || ReviewBundles.SkillBundleId(previous, legacy: true) != installedId)
                throw new IOException($"Found an unmanaged or edited skill at {active}. Move it aside to install the packaged skill.");
        }

        if (ChangedPaths.Kind(snapshot) == PathKind.Missing) PublishSkill(snapshot, replace: false);
        else if (ChangedPaths.Kind(snapshot) != PathKind.Directory || ReviewBundles.SkillBundleId(snapshot, legacy: true) != skillId)
            throw new IOException($"The saved skill at {snapshot} differs from the package");
        if (installedId != skillId) PublishSkill(active, replace: installedId != null);

        void PublishSkill(string destination, bool replace)
        {
            string parent = Path.GetDirectoryName(destination)!;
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
                    if (ChangedPaths.Kind(destination) != PathKind.Directory ||
                        ReviewBundles.SkillBundleId(destination, legacy: true) != installedId)
                        throw new IOException($"The installed skill changed during setup: {destination}");
                    Directory.Move(destination, previous);
                }
                try { Directory.Move(payload, destination); }
                catch
                {
                    if (replace) Directory.Move(previous, destination);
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

    private static void RegisterJson(string path, string name, JsonObject server)
    {
        var kind = ChangedPaths.Kind(path);
        if (kind is not (PathKind.Missing or PathKind.File))
            throw new IOException($"Expected a regular agent configuration file at {path}");
        string? previous = kind == PathKind.File ? File.ReadAllText(path) : null;
        var config = previous == null ? new JsonObject()
            : JsonNode.Parse(previous) as JsonObject ?? throw new InvalidDataException($"Expected a JSON object in {path}");
        if (config["mcpServers"] == null) config["mcpServers"] = new JsonObject();
        var servers = config["mcpServers"] as JsonObject ?? throw new InvalidDataException($"Expected a mcpServers object in {path}");
        if (servers.TryGetPropertyValue(name, out var current))
        {
            if (current is not JsonObject entry || !JsonNode.DeepEquals(entry["command"], server["command"]) ||
                !JsonNode.DeepEquals(entry["type"], server["type"]) || !JsonNode.DeepEquals(entry["args"], server["args"]))
                throw new IOException($"MCP entry {name} differs from the requested configuration in {path}");
            return;
        }
        servers.Add(name, server.DeepClone());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows())
                options.UnixCreateMode = previous == null ? UnixFileMode.UserRead | UnixFileMode.UserWrite : File.GetUnixFileMode(path);
            using (var writer = new StreamWriter(new FileStream(stage, options)))
                writer.WriteLine(config.ToJsonString(OutputContext.Default.Options));
            if ((previous == null && ChangedPaths.Kind(path) != PathKind.Missing)
                || (previous != null && (ChangedPaths.Kind(path) != PathKind.File || File.ReadAllText(path) != previous)))
                throw new IOException($"Agent configuration changed during setup. Retry setup for {path}");
            File.Move(stage, path, overwrite: previous != null);
        }
        finally { File.Delete(stage); }
    }

    private static void RegisterCodex(string home, string name, string executable, string[] args)
    {
        Directory.CreateDirectory(home);
        using var servers = JsonDocument.Parse(Codex("mcp", "list", "--json"));
        foreach (var server in servers.RootElement.EnumerateArray())
        {
            if (server.GetProperty("name").GetString() != name) continue;
            var transport = server.GetProperty("transport");
            if (transport.GetProperty("type").GetString() == "stdio" &&
                transport.GetProperty("command").GetString() == executable &&
                transport.TryGetProperty("args", out var currentArgs) && currentArgs.ValueKind == JsonValueKind.Array &&
                currentArgs.EnumerateArray().Select(x => x.GetString()).SequenceEqual(args))
                return;
            throw new IOException($"MCP entry {name} differs from the requested configuration in {home}");
        }
        _ = Codex(["mcp", "add", name, "--", executable, ..args]);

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
