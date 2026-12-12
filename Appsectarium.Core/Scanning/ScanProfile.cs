using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace Appsectarium;

internal sealed class ScanProfile
{
    private readonly ConcurrentDictionary<string, long> elapsed = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, long> counts = new(StringComparer.Ordinal);
    private static readonly string[] ScanPhases = ("rule_loading discovery rule_compilation source_loading_and_secret_scan source_read rust_module_configuration " +
        "loading_secret_scan project_symbols node_project_context object_input_context csharp_model_context csharp_rpc_context java_project_context " +
        "go_project_context drogon_project_context native_invalidation_context native_copy_context python_project_context finalization " +
        "grammar_initialization catalog_loading pattern_compilation report_materialization report_serialization").Split(' ');
    private static readonly string[] FilePhases = ["parse_context", "declarative_rules", "symbol_rules", "summaries", "security_paths", "postprocessing"];
    internal readonly struct Interval(ScanProfile profile, string phase) : IDisposable
    {
        private readonly long start = Stopwatch.GetTimestamp();
        public void Dispose() => profile.Add(phase, Stopwatch.GetTimestamp() - start);
    }

    internal Interval Measure(string phase) => new(this, phase);
    private void Add(string phase, long ticks) => elapsed.AddOrUpdate(phase, ticks, (_, prior) => prior + ticks);
    internal void Count(string field, int n) => counts.AddOrUpdate(field, n, (_, prior) => prior + n);
    // Resolution runs once, after the parallel file pass. Count a shared call once per reason.
    private readonly HashSet<(Location Call, int Argument, string Reason)> handoffStops = [];
    internal void HandoffStop(CsharpDocument.HandoffCall call, string reason) =>
        handoffStops.Add((call.Call, call.Argument, reason));

    private bool hasParsedInputs;
    internal void SelectWorkers(int jobs, SourceFile[] files)
    {
        int inputs = files.Count(f => f.Language.HasValue);
        Workers = Math.Min(jobs, Math.Max(1, inputs));
        hasParsedInputs = inputs != 0;
    }
    private static readonly string[] NativePasses = ("allocation api_context arithmetic buffer cpp_ownership defined_copy domain_bounds drogon exception_cleanup " +
        "heap_lifetime invalidation libarchive libxml2 lifetime loaded_extent multiplication ownership region_bounds remaining_input " +
        "serialized_blob signedness state toctou vector_borrows").Split(' ');
    private int Workers { get; set; }

    internal JsonObject Result()
    {
        long Micros(string phase) => Stopwatch.GetElapsedTime(0, elapsed.GetValueOrDefault(phase)).Ticks / TimeSpan.TicksPerMicrosecond;
        var scan = new JsonObject { ["total_microseconds"] = Micros("scan") };
        foreach (string phase in ScanPhases) scan[phase + "_microseconds"] = Micros(phase);
        scan["worker_count"] = Workers;
        var analysis = new JsonObject { ["files"] = counts.GetValueOrDefault("files"), ["total_microseconds"] = Micros("analysis") };
        foreach (string phase in FilePhases) analysis[phase + "_microseconds"] = Micros(phase);
        var native = new JsonObject();
        if (hasParsedInputs)
            foreach (string name in NativePasses) native[name] = Micros(name);
        analysis["native_pass_microseconds"] = native;
        foreach (string kind in new[] { "considered", "skipped", "executed" })
        {
            string name = "declarative_patterns_" + kind;
            analysis[name] = counts.GetValueOrDefault(name);
        }
        scan["file_analysis"] = analysis;
        if (handoffStops.Count > 0)
        {
            var stops = new JsonObject();
            foreach (var group in handoffStops.GroupBy(s => s.Reason).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                var examples = new JsonArray();
                foreach (var site in group.OrderBy(s => s.Call.Path, StringComparer.Ordinal)
                    .ThenBy(s => s.Call.Start.ByteOffset).ThenBy(s => s.Argument).Take(3))
                    examples.Add((JsonNode)new JsonObject { ["path"] = site.Call.Path, ["line"] = site.Call.Start.Line,
                        ["column"] = site.Call.Start.Column, ["argument"] = site.Argument + 1 });
                stops[group.Key] = new JsonObject { ["count"] = group.Count(), ["examples"] = examples };
            }
            scan["csharp_handoff_stops"] = stops;
        }
        var inventory = new JsonObject();
        foreach (string name in new[] { "normalize_scan", "entries", "normalize_cache", "fingerprint", "write" })
            if (elapsed.ContainsKey("inventory_" + name)) inventory[name] = Micros("inventory_" + name);
        if (inventory.Count > 0) scan["inventory_microseconds"] = inventory;
        return scan;
    }
}
