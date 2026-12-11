using System.Text.Json.Nodes;

namespace Appsectarium;

internal static partial class Program
{
    private const string PortableWorkspaceConfig = ".mcp.json";

    private static string WorkspaceConfig(string root, bool codex) =>
        codex ? CodexWorkspaceConfig(root) : Path.Combine(root, PortableWorkspaceConfig);

    private static string[] WorkspaceArgs(string version, bool codex)
    {
        string[] args = ["mcp", "stdio", "--workspace-root", ".", "--expected-version", version];
        return codex ? args : [..args, "--workspace-config", PortableWorkspaceConfig];
    }

    private static string? WorkspaceVersion(string[] args, bool codex) =>
        args is [_, _, _, _, _, var pin, ..] && Version.TryParse(pin, out var version) &&
        version.Build >= 0 && version.Revision == -1 && args.SequenceEqual(WorkspaceArgs(pin, codex)) ? pin : null;

    private static void VerifyWorkspacePin(string path, string? version, bool updatePin)
    {
        if (version != null && version != Scanner.EngineVersion && !updatePin)
            throw new IOException($"The workspace pins Appsectarium {version} in {path}. Run setup with that release or pass --update-pin to change the pin to {Scanner.EngineVersion}.");
    }

    private static string FindSetupWorkspace(string start, string version, bool codex)
    {
        string root = ChangedPaths.Resolve(Path.GetFullPath(start));
        if (!Directory.Exists(root)) throw new ArgumentException("--workspace-root must be an existing directory");
        for (var directory = new DirectoryInfo(root); directory != null; directory = directory.Parent)
        {
            string config = WorkspaceConfig(directory.FullName, codex);
            var entry = ReadSetupEntry(config, codex, workspace: true);
            if (entry != null)
            {
                if (entry.WorkspaceVersion == version && entry.Enabled) return directory.FullName;
                throw new IOException($"The Appsectarium workspace registration in {config} does not match this launcher. Run Appsectarium setup for this checkout.");
            }

            // A nested repository or worktree must have its own binding.
            if (ChangedPaths.Kind(Path.Combine(directory.FullName, ".git")) != PathKind.Missing) break;
        }
        string format = codex ? "Codex" : PortableWorkspaceConfig;
        throw new IOException($"No Appsectarium {format} workspace registration was found from {root}. Run setup from the intended checkout.");
    }

    private static string? JsonWorkspaceVersion(JsonNode? entry) =>
        entry is JsonObject server && server.All(field => field.Key is "type" or "command" or "args" or "tools") &&
        SetupJsonText(server["type"]) == "stdio" && SetupJsonText(server["command"]) == SetupServerName &&
        (server["tools"] == null || SetupJsonStrings(server["tools"]) != null) &&
        SetupJsonStrings(server["args"]) is { } args ? WorkspaceVersion(args, codex: false) : null;

    private static string? SetupJsonText(JsonNode? value) =>
        value is JsonValue scalar && scalar.TryGetValue<string>(out var text) ? text : null;

    private static string[]? SetupJsonStrings(JsonNode? value) =>
        value is JsonArray array && array.All(item => SetupJsonText(item) != null)
            ? array.Select(item => SetupJsonText(item)!).ToArray() : null;
}
