using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Appsectarium.Reporting;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Appsectarium;

internal static partial class Program
{
    private const string PackagedSkillName = "appsectarium";

    private static string PackagedSkillPath => Path.Combine(AppContext.BaseDirectory, "skills", PackagedSkillName);

    private static (string Root, string? Project) ResolveMcpBinding(Dictionary<string, string> options)
    {
        string root = ChangedPaths.Resolve(Path.GetFullPath(RequireOption(options, "--source-root")));
        if (!Directory.Exists(root)) throw new ArgumentException("--source-root must be an existing directory");
        string? project = options.GetValueOrDefault("--project-run");
        if (project == null) return (root, null);
        project = ChangedPaths.Resolve(Path.GetFullPath(project));
        CheckMcpProject(root, project);
        return (root, project);
    }

    private static void CheckMcpProject(string root, string project)
    {
        var receipt = ProjectReceipt.Resolve(project);
        string source = ChangedPaths.Resolve((string)receipt["source_root"]!);
        if (Path.GetRelativePath(root, source) != ".")
            throw new ArgumentException("--project-run must refer to the bound source root");
    }

    private static async Task RunMcp(Dictionary<string, string> options)
    {
        string? version = options.GetValueOrDefault("--expected-version");
        if (version != null && version != Scanner.EngineVersion)
            throw new InvalidDataException($"This MCP registration requires Appsectarium {version}. Found {Scanner.EngineVersion}.");
        string? workspaceConfig = options.GetValueOrDefault("--workspace-config");
        if (workspaceConfig != null && (workspaceConfig != PortableWorkspaceConfig || !options.ContainsKey("--workspace-root")))
            throw new ArgumentException("--workspace-config accepts .mcp.json with --workspace-root");
        if (options.Remove("--workspace-root", out var workspace))
        {
            if (options.ContainsKey("--source-root") || options.ContainsKey("--project-run") || version == null)
                throw new ArgumentException("--workspace-root requires --expected-version and supplies the source root");
            string checkout = FindSetupWorkspace(workspace, version, codex: workspaceConfig == null);
            ProjectReceipt.Outside(checkout, Environment.ProcessPath ?? throw new IOException("Cannot locate the executable"));
            ProjectReceipt.Outside(checkout, PackagedSkillPath);
            options.Add("--source-root", checkout);
        }
        var (root, project) = ResolveMcpBinding(options);
        if (!File.Exists(Path.Combine(PackagedSkillPath, "SKILL.md")))
            throw new IOException("The matching skill is missing. Run MCP from the complete Appsectarium package.");

        var tools = new McpServerPrimitiveCollection<McpServerTool>
        {
            new LocalMcpTool("scan_candidates", "Collect source evidence and candidate paths in the bound checkout.",
                """
                {
                  "type": "object",
                  "properties": {
                    "changed_from": {"type": "string", "description": "Git base revision. Omit for a whole-tree scan."},
                    "target": {"type": "string", "description": "Git target revision matching the clean checkout's HEAD."},
                    "merge_base": {"type": "boolean", "default": false},
                    "diff_mode": {"type": "string", "enum": ["full", "impact", "files"]},
                    "csharp_hops": {"type": "integer", "minimum": 2, "maximum": 7, "default": 3, "description": "Maximum C# calls followed per input. Deeper scans can produce many more reviews."},
                    "include_tests": {"type": "boolean", "default": false}
                  },
                  "additionalProperties": false
                }
                """, args =>
                {
                    var repo = new Repository(root);
                    var changes = ChangeRequest.Read(repo, args.Text("changed_from"), null, args.Text("target"),
                        args.Flag("merge_base"), args.Text("diff_mode"), "full");
                    var scan = ScanReport.Read(repo, args.Flag("include_tests"), Math.Min(32, Environment.ProcessorCount), changes,
                        csharpHops: args.PositiveInteger("csharp_hops", CsharpScanner.DefaultHops));
                    return JsonSerializer.SerializeToElement(ScanCandidates.Build(scan), OutputContext.Default.JsonObject);
                }),
            new LocalMcpTool("source_excerpt", "Read a bounded line range from a repository-relative source path.",
                """
                {
                  "type": "object",
                  "properties": {
                    "path": {"type": "string"},
                    "start_line": {"type": "integer", "minimum": 1},
                    "end_line": {"type": "integer", "minimum": 1}
                  },
                  "required": ["path", "start_line", "end_line"],
                  "additionalProperties": false
                }
                """, args =>
                {
                    var excerpt = Queries.Source(new Repository(root), args.Text("path") ?? throw new ArgumentException("Expected path"),
                        args.PositiveInteger("start_line"), args.PositiveInteger("end_line"));
                    return JsonSerializer.SerializeToElement(excerpt, OutputContext.Default.QuerySourceMatch);
                })
        };
        if (project != null)
        {
            tools.Add(new LocalMcpTool("review_status", "Read the bound review's progress and outstanding checks.",
                """{"type":"object","properties":{},"additionalProperties":false}""",
                _ =>
                {
                    CheckMcpProject(root, project);
                    var status = ReviewBundles.StateCommand("state-status", new() { ["--project-run"] = project });
                    return JsonSerializer.SerializeToElement(status, OutputContext.Default.JsonObject);
                }));
        }

#pragma warning disable MCPEXP005 // The SDK marks its SEP-2640 API experimental.
        var files = ReviewBundles.SkillFiles(PackagedSkillPath).Select(file => new McpServerSkillFile
        {
            Path = file.Relative,
            Content = File.ReadAllBytes(file.Path)
        }).ToArray();
        var digests = files.Select(file => (file.Path, Convert.ToHexStringLower(SHA256.HashData(file.Content.Span)))).ToArray();
        string skillBundleId = ReviewBundles.SkillBundleId(digests);
        string packageId = ReviewBundles.SkillBundleId(digests, legacy: true);
        string packageSha256 = packageId[(packageId.IndexOf(':') + 1)..];
        var builder = new ServiceCollection().AddMcpServer(options =>
        {
            options.ServerInfo = new() { Name = "appsectarium", Version = Scanner.EngineVersion };
            options.ServerInstructions = "Use the appsectarium skill for Appsectarium reviews. Confirm the checkout matches the requested source before using these tools.\n"
                + $"{McpCheckoutLine(root)}\n"
                + (project == null ? "Review status becomes available when a saved review is bound at startup.\n" : $"Saved review: {project}\n")
                + $"Skill bundle {skillBundleId}. {McpPackageDigestLine(packageSha256)} "
                + $"This release's local --skill-root is {PackagedSkillPath}. Its scanner executable is {Environment.ProcessPath}.";
            options.ToolCollection = tools;
        }).WithStdioServerTransport();
        builder.WithSkillPackages([McpServerSkillPackage.Create(files)]);
#pragma warning restore MCPEXP005
        await using var services = builder.Services.BuildServiceProvider();
        await services.GetRequiredService<McpServer>().RunAsync();
    }

    private static string McpCheckoutLine(string root) => "Bound checkout: " + JsonValue.Create(root)!.ToJsonString(OutputContext.Default.Options);

    private static string McpPackageDigestLine(string digest) => $"Skill package SHA-256 {digest}.";

    private sealed class LocalMcpTool(string name, string description, string schema, Func<McpArguments, JsonElement> run) : McpServerTool
    {
        public override Tool ProtocolTool { get; } = new()
        {
            Name = name,
            Description = description,
            InputSchema = ParseSchema(schema),
            Annotations = new() { ReadOnlyHint = true, OpenWorldHint = false }
        };

        public override IReadOnlyList<object> Metadata => [];

        public override async ValueTask<CallToolResult> InvokeAsync(RequestContext<CallToolRequestParams> request,
            CancellationToken cancellationToken = default)
        {
            try
            {
                var args = new McpArguments(request.Params?.Arguments, ProtocolTool.InputSchema.GetProperty("properties"));
                var result = await Task.Run(() => run(args), cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return new() { StructuredContent = result, Content = [new TextContentBlock { Text = result.GetRawText() }] };
            }
            catch (Exception error) when (error is ArgumentException or IOException or InvalidDataException or UnauthorizedAccessException
                or JsonException or Microsoft.Data.Sqlite.SqliteException)
            {
                return new() { IsError = true, Content = [new TextContentBlock { Text = error.Message }] };
            }
        }

        private static JsonElement ParseSchema(string schema)
        {
            using var document = JsonDocument.Parse(schema);
            return document.RootElement.Clone();
        }
    }

    private sealed class McpArguments
    {
        private readonly IDictionary<string, JsonElement> values;

        public McpArguments(IDictionary<string, JsonElement>? values, JsonElement properties)
        {
            this.values = values ?? new Dictionary<string, JsonElement>();
            foreach (string key in this.values.Keys)
                if (!properties.TryGetProperty(key, out _)) throw new ArgumentException($"Unexpected argument {key}");
        }

        public string? Text(string key)
        {
            if (!values.TryGetValue(key, out var value)) return null;
            return value.ValueKind == JsonValueKind.String && value.GetString() is string text && !string.IsNullOrWhiteSpace(text)
                ? text : throw new ArgumentException($"Expected a non-empty string for {key}");
        }

        public bool Flag(string key)
        {
            if (!values.TryGetValue(key, out var value)) return false;
            return value.ValueKind switch
            {
                JsonValueKind.False => false,
                JsonValueKind.True => true,
                _ => throw new ArgumentException($"Expected a boolean for {key}")
            };
        }

        public int PositiveInteger(string key, int? fallback = null)
        {
            if (!values.TryGetValue(key, out var value) && fallback.HasValue) return fallback.Value;
            return value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number) && number > 0
                ? number : throw new ArgumentException($"Expected a positive integer for {key}");
        }
    }
}
