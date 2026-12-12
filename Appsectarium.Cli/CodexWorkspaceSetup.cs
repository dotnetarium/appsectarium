using Tomlyn;
using Tomlyn.Model;

namespace Appsectarium;

internal static partial class Program
{
    private static string CodexWorkspaceConfig(string root)
    {
        string directory = Path.Combine(root, ".codex");
        if (ChangedPaths.Kind(directory) is not (PathKind.Missing or PathKind.Directory))
            throw new IOException($"Expected a regular workspace configuration directory at {directory}");
        return Path.Combine(directory, "config.toml");
    }

    private static Action PrepareCodexWorkspace(string path, bool updatePin)
    {
        string? previous = ReadSetupConfig(path);
        var entry = ReadCodexEntry(previous, path);
        string? version = CodexWorkspaceVersion(entry);
        VerifyWorkspacePin(path, version, updatePin);
        if (version == Scanner.EngineVersion) return PrepareSetupConfig(path, previous, null);

        string newline = previous?.Contains("\r\n", StringComparison.Ordinal) == true ? "\r\n" : "\n";
        string added = WorkspaceEntry(Scanner.EngineVersion, newline);
        string updated;
        if (entry == null)
            updated = string.IsNullOrEmpty(previous) ? added : previous + newline + newline + added;
        else
        {
            string? old = version == null ? null : WorkspaceEntry(version, newline);
            int offset = old == null ? -1 : previous!.IndexOf(old, StringComparison.Ordinal);
            if (offset < 0 || previous!.LastIndexOf(old!, StringComparison.Ordinal) != offset)
                throw new IOException($"An existing Appsectarium MCP entry in {path} needs a manual version update");
            updated = previous[..offset] + added + previous[(offset + old!.Length)..];
        }
        if (CodexWorkspaceVersion(ReadCodexEntry(updated, path)) != Scanner.EngineVersion)
            throw new IOException($"Could not verify the Appsectarium MCP entry in {path}");
        return PrepareSetupConfig(path, previous, updated);

        static string WorkspaceEntry(string pin, string newline) => string.Join(newline,
            "# Appsectarium workspace setup", "[mcp_servers.appsectarium]", "command = \"appsectarium\"",
            "args = [" + string.Join(", ", WorkspaceArgs(pin, codex: true).Select(arg => "\"" + arg + "\"")) + "]", "");
    }

    private static TomlTable? ReadCodexEntry(string? text, string path)
    {
        if (text == null) return null;
        TomlTable config;
        try { config = TomlSerializer.Deserialize(text, AdvisoryTomlContext.Default.TomlTable) ?? new(); }
        catch (TomlException error) { throw new InvalidDataException($"Could not read TOML configuration {path}: {error.Message}", error); }
        if (!config.TryGetValue("mcp_servers", out var item)) return null;
        if (item is not TomlTable servers) throw new InvalidDataException($"Expected an mcp_servers table in {path}");
        if (!servers.TryGetValue(SetupServerName, out var entry)) return null;
        return entry as TomlTable ?? throw new InvalidDataException($"Expected an Appsectarium MCP table in {path}");
    }

    private static string[]? CodexEntryArgs(TomlTable entry) =>
        entry.TryGetValue("args", out var value) && value is TomlArray args && args.All(arg => arg is string)
            ? args.Cast<string>().ToArray() : null;

    private static string? CodexWorkspaceVersion(TomlTable? entry) =>
        entry is { Count: 2 } && entry.TryGetValue("command", out var command) && command as string == SetupServerName &&
        CodexEntryArgs(entry) is { } args ? WorkspaceVersion(args, codex: true) : null;
}
