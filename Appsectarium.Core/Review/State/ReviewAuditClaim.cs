using System.Text.Json.Nodes;
using Appsectarium.Reporting;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private sealed record AuditClose(string Project, ulong Generation, JsonObject Parent, string[]? FastReviewIds)
    {
        internal static AuditClose ReadReceipt(string path, Dictionary<string,string> options)
        {
            Require(!new[] { "--project-run", "--expected-generation", "--retry" }.Any(options.ContainsKey), "A close receipt supplies the project and previous generation");
            string? policy = options.GetValueOrDefault("--policy");
            Require(policy == null || policy == "comprehensive", "A receipt claim supports Comprehensive scope extension");
            var receipt = Read(path);
            var binding = ClosedReport.ReadCloseBinding(receipt);
            var (projectPath, digest, generation) = binding;
            var project = ProjectReceipt.Open(projectPath);
            ClosedReport.CheckAdmittedProject(project, binding, "Admitted project differs from the close receipt");
            var report = ClosedReport.ReadReceipt(binding, true);
            var records = Objects(report["decision_records"]).ToArray();
            Require(policy != null || records.Length > 0, "Closed report has no admitted decisions to audit");
            string[]? fastReviewIds = null;
            if (options.TryGetValue("--fast-review-ids", out var selection))
            {
                Require(policy == null, "A Fast audit cannot extend the review policy");
                fastReviewIds = selection.Split(',').Order(ChangedSnapshot.PathOrder).ToArray();
                var admitted = records.Select(r => Str(r["response"]?["review_id"])).ToHashSet(StringComparer.Ordinal);
                Require(fastReviewIds.Distinct(StringComparer.Ordinal).Count() == fastReviewIds.Length &&
                    fastReviewIds.All(admitted.Contains), "Fast audit IDs must be distinct, nonempty and admitted by the close receipt");
            }
            return new(projectPath, generation, new() { ["sequence"] = Number(receipt, "sequence"), ["findings_sha256"] = digest }, fastReviewIds);
        }
    }

    private sealed partial class LocalReviewState
    {
        internal void CheckAuditBuild(string key, ulong generation, JsonObject parent, string digest)
        {
            if (!streams.TryGetValue(key, out var stream)) return;
            var current = stream.Current;
            if (current.Generation != generation || current.ClosedAt != Num(parent["sequence"]) || current.ReportDigest != Str(parent["findings_sha256"])) return;
            if (current.Plans.LastOrDefault()?["plan"]?["runtime"] is {} runtime)
                Require(Str(runtime["engine_version"]) == Scanner.EngineVersion && Str(runtime["engine_sha256"]) == digest, "Follow-up review requires the build that closed the parent plan");
        }

        private static JsonObject? AuditPlan(StreamState stream, JsonObject cmd, string snapshot, string[]? fastReviewIds)
        {
            if (cmd["audit_parent"] is not {} parent)
            {
                Require(cmd["continuation_policy"] == null && cmd["routed_source_generation"] == null && fastReviewIds == null,
                    "Audit continuation requires a close receipt");
                return null;
            }
            var prior = stream.Attempts.LastOrDefault();
            Require(prior != null && prior.ClosedAt == Number(parent, "sequence") && prior.ReportDigest == String(parent, "findings_sha256") && prior.Snapshot == snapshot,
                "Audit receipt differs from the journal close or source snapshot");
            var plan = prior!.Plans.LastOrDefault()?["plan"]?.DeepClone().AsObject() ?? throw new InvalidDataException("Closed generation lacks a completion plan");
            if (fastReviewIds != null)
            {
                Require(cmd["continuation_policy"] == null && plan["runtime"] == null,
                    "Fast nominations require a manual receipt audit without scope extension");
                var selected = Words(plan, "selected_review_ids").ToHashSet(StringComparer.Ordinal);
                Require(fastReviewIds.Length > 0 && fastReviewIds.Distinct(StringComparer.Ordinal).Count() == fastReviewIds.Length &&
                    fastReviewIds.All(selected.Contains), "Fast audit IDs must be distinct and selected in the parent plan");
                foreach (string review in fastReviewIds)
                {
                    var subject = Subject(prior.Binding["subjects"]![review]!, prior.Binding["assessment_context"], prior.Binding["deployment"]);
                    Require(stream.Heads.TryGetValue(subject, out var heads) && heads.Count == 1 && prior.Admissions.Contains(heads.Single()),
                        "Fast nominations require current decisions admitted by the parent generation");
                }
            }
            if (cmd["continuation_policy"] == null) return plan;

            Require(Str(cmd["continuation_policy"]) == "comprehensive" && Str(plan["policy"]) == "value" && prior.Binding["impact_scope"] == null,
                "Comprehensive continuation requires a closed full-repository Value plan");
            var runtime = plan["runtime"]?.AsObject();
            if (Num(cmd["routed_source_generation"]) is {} routed)
            {
                Require(runtime != null, "Routed Value plan has no bound runtime");
                var source = stream.Attempts.FirstOrDefault(a => a.Generation == routed);
                Require(prior.OriginGeneration > 0 && prior.OriginGeneration - 1 == routed && source != null && source.Generation < prior.Generation &&
                    source.Binding["impact_scope"] == null && JsonNode.DeepEquals(source.Binding["source_fingerprint"], prior.Binding["source_fingerprint"]) &&
                    JsonNode.DeepEquals(source.Binding["repository"], prior.Binding["repository"]), "Routed source generation differs from this review");
                var original = source!.Plans.LastOrDefault()?["plan"]?["runtime"]?.AsObject() ?? throw new InvalidDataException("Missing original routed runtime");
                var native = original.DeepClone().AsObject();
                native["provider"] = Copy(Object(native, "orchestration")["expert"]);
                native.Remove("orchestration");
                Require(JsonNode.DeepEquals(native, runtime), "Closed runtime differs from the original expert owner");
                plan["runtime"] = runtime = original.DeepClone().AsObject();
            }
            if (runtime != null) runtime["policy"] = "comprehensive";
            return ComprehensiveExtension(prior, plan);
        }

        private static JsonObject ComprehensiveExtension(Attempt prior, JsonNode plan)
        {
            var excluded = prior.Binding["comprehensive_exclusions"] as JsonObject;
            // The plan hash uses the declared field order, including optional exclusions.
            var extended = Pick(plan, "schema_version", "inventory_input_fingerprint", "policy");
            extended["policy"] = "comprehensive";
            if (plan["runtime"] is {} runtime) extended["runtime"] = Copy(runtime);
            extended["selected_review_ids"] = JsonStrings(Object(prior.Binding, "subjects").Select(p => p.Key).Where(id => excluded?.ContainsKey(id) != true).Order(ChangedSnapshot.PathOrder));
            extended["deferred_review_ids"] = new JsonObject();
            if (excluded != null) extended["excluded_review_ids"] = Copy(excluded);
            extended["change_pass"] = Copy(plan["change_pass"]);
            extended["native_coverage_limits"] = Copy(plan["native_coverage_limits"]);
            return extended;
        }
    }
}
