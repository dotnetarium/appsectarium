using System.Text.Json;
using System.Text.Json.Nodes;
using Appsectarium.Reporting;
using Microsoft.Data.Sqlite;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private const string NativeDeltaKind = "mehscan-native-delta-snapshot/v1";

    internal static JsonObject NativeDeltaBaseline(string closeReceipt)
    {
        var (root, snapshot, stream, store, batch, inventory, admission) = ReadClosedMemory(closeReceipt, includeReviewDependencies: true);
        var reviews = inventory["identity_catalog"]!["subjects"]!.AsObject();
        var signals = NativeDeltaSignals(inventory, reviews);
        var records = Objects(admission["records"]).ToDictionary(r => Str(r["response"]!["review_id"])!, StringComparer.Ordinal);
        string? deployment = Str(admission["deployment"]);
        return ReadNativeDeltaStore(root, snapshot, store, cmd =>
        {
            var baseline = NativeDeltaBinding(inventory, snapshot, stream, deployment);
            baseline["kind"] = NativeDeltaKind;
            baseline["batch"] = batch;
            baseline["retained_snapshot"] = snapshot.Id;
            baseline["sharing"] = SharingBinding(cmd, snapshot.Repository);
            baseline["reviews"] = MapObjects(reviews.OrderBy(p => p.Key, StringComparer.Ordinal).Select(pair =>
            {
                var row = Pick(pair.Value, "subject_key", "continuity");
                row["review_id"] = pair.Key;
                row["native_signal_sha256"] = signals[pair.Key];
                string? id = Str(records.GetValueOrDefault(pair.Key)?["decision_id"]);
                row["decision_id"] = id;
                var dependency = id == null ? null : admission["review_dependencies"]![id];
                row["settled"] = Flag(dependency?["settled"]);
                row["premises"] = Copy(dependency?["premises"]);
                return row;
            }));
            ValidateNativeDeltaBatch(cmd, snapshot, baseline);
            baseline["snapshot_id"] = DeltaSnapshotId(NativeDeltaKind, baseline);
            Require(JsonSerializer.SerializeToUtf8Bytes(baseline, OutputContext.Default.JsonObject).Length < MaxDeltaSnapshotBytes,
                "Native delta snapshot exceeds the baseline size limit");
            return baseline;
        });
    }

    internal static JsonObject NativeDelta(string projectRun, string baselinePath)
    {
        var project = ProjectReceipt.Resolve(projectRun);
        Require(Str(project["memory"]?["reason"]) != "temporary_mode", "Native delta requires persistent review memory");
        string root = BoundRoot(Str(project["source_root"])!);
        var cache = BoundProjectInventory(root, Str(project["inventory"])!, out string fingerprint);
        Require(Str(project["inventory_fingerprint"]) == fingerprint, "Native delta inventory differs from its project receipt");
        var snapshot = CaptureSources(root, cache, fingerprint, retainSource: true);
        string stream = Str(project["stream"])!;
        string? deployment = Str(project["deployment"]);
        var baseline = ReadNativeDeltaBaseline(root, baselinePath);
        var head = NativeDeltaBinding(cache, snapshot, stream, deployment);
        Require(new[] { "repository", "stream", "deployment", "assessment_context" }.All(k => JsonNode.DeepEquals(baseline[k], head[k])),
            "Native delta baseline belongs to a different repository, stream, deployment or assessment context");

        return ReadNativeDeltaStore(root, snapshot, Str(project["memory_store"]), cmd =>
        {
            ValidateNativeDeltaBatch(cmd, snapshot, baseline);
            var subjects = cache["identity_catalog"]!["subjects"]!.AsObject();
            var knowledge = WorkKnowledge.Select(cmd, root, snapshot, stream, deployment, subjects);
            Require(JsonNode.DeepEquals(knowledge.Sharing, baseline["sharing"]), "Native delta baseline belongs to a different sharing audience");
            var comparison = CompareMemory(cmd, snapshot, stream, Str(baseline["batch"])!, SchemaVersion(cmd), includeQuestions: true);
            var observations = Objects(comparison["assessments"]).ToDictionary(r => Str(r["review_id"])!, StringComparer.Ordinal);
            var previous = Objects(baseline["reviews"]).ToArray();
            var decisions = previous.Where(r => r["decision_id"] != null).ToArray();
            Require(decisions.Length == observations.Count && decisions.All(r =>
                Str(observations.GetValueOrDefault(Str(r["review_id"])!)?["decision_id"]) == Str(r["decision_id"])),
                "Native delta baseline decisions differ from the retained batch");
            var changes = SnapshotChanges(cmd, snapshot, Str(baseline["retained_snapshot"])!);
            return CompareNativeDelta(baseline, head, previous, subjects, NativeDeltaSignals(cache, subjects),
                cache["marker_signals"] as JsonObject, observations, knowledge, changes);
        });
    }

    private static JsonObject NativeDeltaBinding(JsonObject cache, LocalSnapshot source, string stream, string? deployment) => new()
    {
        ["repository"] = Copy(source.Repository), ["stream"] = stream, ["deployment"] = deployment,
        ["assessment_context"] = Copy(cache["identity_catalog"]!["assessment_context"]),
        ["source_fingerprint"] = source.Source, ["inventory_fingerprint"] = source.Inventory, ["catalog_revision"] = CatalogPack.Current.Revision,
        ["inventory_scope"] = cache["scan"]!["impact_scope"] != null ? "impact" :
            Num(cache["marker_admission"]?["page"]) > 0 ? "marker_page" : "full"
    };

    private static Dictionary<string, string?> NativeDeltaSignals(JsonObject cache, JsonObject subjects)
    {
        var scan = cache["scan"]!.AsObject();
        var evidence = Objects(scan["evidence"]).ToDictionary(e => Str(e["id"])!, e => Digest(WireJson(e)), StringComparer.Ordinal);
        if (cache["marker_signals"] is JsonObject markers)
            foreach (var (id, digest) in markers)
                if (Str(digest) is {} hash && ValidPublishedHash(hash)) evidence.TryAdd(id, hash);
        var paths = Objects(ScanCandidates.Build(scan)["candidates"]).ToDictionary(c => "review-" + Str(c["id"])![5..],
            c => Digest(WireJson(c)), StringComparer.Ordinal);
        return subjects.ToDictionary(p => p.Key, p =>
        {
            var path = paths.GetValueOrDefault(p.Key);
            if (!evidence.TryGetValue(Str(p.Value!["anchor_id"])!, out var anchor) || p.Value["source_anchor_id"] != null && path == null)
                return null;
            return MemoryHash("native-delta-signal/v1", anchor, path);
        }, StringComparer.Ordinal);
    }

    private static JsonObject ReadNativeDeltaStore(string root, LocalSnapshot snapshot, string? store, Func<SqliteCommand, JsonObject> read)
    {
        try
        {
            using var memory = new MemoryReadScope { Guard = LockKnowledgeStore(root, snapshot.Repository, ref store) };
            Require(File.Exists(store), "Native delta requires a store containing the retained batch");
            memory.Open(store!);
            return read(memory.Command!);
        }
        catch (SqliteException e) { throw new InvalidDataException($"Local native delta database: {e.Message}", e); }
    }

    private static void ValidateNativeDeltaBatch(SqliteCommand cmd, LocalSnapshot snapshot, JsonObject baseline)
    {
        Require(SchemaVersion(cmd) >= 4, "Native delta requires retained dependency observations");
        bool scoped = HasMemoryTable(cmd, "review_batch_deployments");
        string join = scoped ? "LEFT JOIN review_batch_deployments d ON d.batch_id=b.id" : "";
        string deployment = scoped ? "COALESCE(d.deployment,'')" : "''";
        Bind(cmd, $"""
            SELECT 1 FROM assessment_batches b JOIN snapshots s ON s.id=b.snapshot_id
            JOIN dependency_batches deps ON deps.batch_id=b.id {join}
            WHERE b.id=$p0 AND b.snapshot_id=$p1 AND b.inventory_fingerprint=$p2 AND b.stream=$p3
                AND s.repository_id=$p4 AND s.source_fingerprint=$p5 AND b.attempt_status IN ('finished','incomplete') AND {deployment}=$p6
            """, Str(baseline["batch"]), Str(baseline["retained_snapshot"]), Str(baseline["inventory_fingerprint"]), Str(baseline["stream"]),
            snapshot.RepositoryId, Str(baseline["source_fingerprint"]), Str(baseline["deployment"]) ?? "");
        Require(cmd.ExecuteScalar() != null, "Native delta baseline differs from the retained batch or its scope");
    }

    private static JsonObject ReadNativeDeltaBaseline(string root, string path)
    {
        ProjectReceipt.Outside(root, Path.GetFullPath(path));
        using var doc = ParseIntake(ReadIntakeBytes(path, "Native delta baseline", MaxDeltaSnapshotBytes));
        var raw = doc.RootElement;
        ContractFields(raw, "kind", "repository", "stream", "deployment", "assessment_context", "source_fingerprint", "inventory_fingerprint",
            "catalog_revision", "inventory_scope", "batch", "retained_snapshot", "sharing", "reviews", "snapshot_id");
        var baseline = JsonObject.Create(raw.Clone())!;
        Require(Text(raw, "kind") == NativeDeltaKind && Text(raw, "snapshot_id") == DeltaSnapshotId(NativeDeltaKind, baseline),
            "Invalid native delta snapshot or digest");
        Require(new[] { "inventory_fingerprint", "catalog_revision", "batch", "retained_snapshot" }.All(k => ValidPublishedHash(Text(raw, k))) &&
            HasHashPrefix(Text(raw, "source_fingerprint"), "review-sources-v1-") && Text(raw, "inventory_scope") is "full" or "impact" or "marker_page",
            "Invalid native delta binding");
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var review in Array(raw, "reviews"))
        {
            ContractFields(review, "review_id", "subject_key", "continuity", "decision_id", "settled", "premises", "native_signal_sha256");
            Require(ids.Add(Text(review, "review_id")) && HasHashPrefix(Text(review, "subject_key"), "mehscanSubject/v1:") &&
                Text(review, "continuity") is "structural" or "ambiguous" or "snapshot_bound" or "unscoped" &&
                Field(review, "settled").ValueKind is JsonValueKind.True or JsonValueKind.False,
                "Invalid or duplicate native delta review");
            string? decision = ModelNullableText(review, "decision_id");
            Require(decision == null || HasHashPrefix(decision, "mehscanDecision/v1:"), "Invalid native delta decision");
            string? signal = ModelNullableText(review, "native_signal_sha256");
            Require(signal == null || ValidPublishedHash(signal), "Invalid native delta signal hash");
            if (Field(review, "premises").ValueKind != JsonValueKind.Null) Strings(review, "premises");
        }
        return baseline;
    }

    private static JsonObject CompareNativeDelta(JsonObject baseline, JsonObject head, JsonObject[] previous, JsonObject subjects,
        Dictionary<string, string?> signals, JsonObject? markerSignals, Dictionary<string, JsonObject> observations, WorkKnowledge knowledge,
        JsonObject changes)
    {
        var oldSubjects = previous.ToLookup(r => Str(r["subject_key"])!, StringComparer.Ordinal);
        var oldIds = previous.ToDictionary(r => Str(r["review_id"])!, StringComparer.Ordinal);
        var currentSubjects = subjects.GroupBy(p => Str(p.Value!["subject_key"])!).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        bool catalogChanged = Str(baseline["catalog_revision"]) != Str(head["catalog_revision"]);
        bool fullBaseline = Str(baseline["inventory_scope"]) == "full";
        bool limitedCoverage = !fullBaseline || Str(head["inventory_scope"]) != "full";
        bool sameInventory = !catalogChanged && Str(baseline["source_fingerprint"]) == Str(head["source_fingerprint"]) &&
            Str(baseline["inventory_fingerprint"]) == Str(head["inventory_fingerprint"]);
        var matched = new HashSet<string>(StringComparer.Ordinal);
        var work = new List<string>();
        var affected = new List<string>();
        var changedPaths = Words(changes, "added").Concat(Words(changes, "modified")).Concat(Words(changes, "removed")).ToHashSet(StringComparer.Ordinal);
        var queue = new JsonObject { ["initial_review"] = new JsonArray(), ["follow_up"] = new JsonArray(), ["revalidate"] = new JsonArray() };
        var results = new JsonArray();
        foreach (var (id, subject) in subjects.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            string key = Str(subject!["subject_key"])!;
            var candidates = oldSubjects[key].ToArray();
            var reasons = new List<string>();
            JsonObject? prior = null, observed = null;
            var exact = oldIds.GetValueOrDefault(id);
            // A C# operation marker can depend on the snapshot for its subject key
            // even though its exact scanner signal is unchanged. This only locates
            // the retained assessment. All dependency and premise checks still apply.
            bool sameMarker = Str(subject["continuity"]) == "snapshot_bound" && Str(exact?["continuity"]) == "snapshot_bound" &&
                Str(subject["relationship_scope"]?["kind"]) == "operation_question" &&
                Str(subject["primary_location_fingerprint"]?["location"]?["path"])?.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) == true &&
                Str(subject["anchor_id"]) is {} anchor && markerSignals?.ContainsKey(anchor) == true &&
                signals[id] is {} signalDigest && Str(exact?["native_signal_sha256"]) == signalDigest;
            if (sameMarker || sameInventory && Str(exact?["subject_key"]) == key) candidates = [exact!];
            else if (Str(subject["continuity"]) == "ambiguous" || currentSubjects[key] > 1 || candidates.Length > 1 ||
                candidates.Any(r => Str(r["continuity"]) == "ambiguous"))
                reasons.Add("subject_binding_ambiguous");
            else if (candidates.Length == 0) reasons.Add(oldIds.ContainsKey(id) ? "subject_binding_changed" : "new_or_unmatched_review");
            if (reasons.Count == 0)
            {
                var candidate = candidates[0];
                if (!sameMarker && Str(baseline["source_fingerprint"]) != Str(head["source_fingerprint"]) &&
                    (Str(subject["continuity"]) != "structural" || Str(candidate["continuity"]) != "structural"))
                    reasons.Add("subject_binding_unavailable");
                else
                {
                    prior = candidate;
                    string previousId = Str(prior["review_id"])!;
                    matched.Add(previousId);
                    observed = observations.GetValueOrDefault(previousId);
                    if (observed == null)
                    {
                        reasons.Add("baseline_unassessed");
                        if (Str(prior["native_signal_sha256"]) is {} oldSignal && signals[id] is {} signal && oldSignal != signal)
                            reasons.Add("native_signal_changed");
                    }
                    else
                    {
                        if (!Flag(prior["settled"])) reasons.Add("baseline_pending");
                        if (catalogChanged) reasons.Add("catalog_changed");
                        if (Str(prior["native_signal_sha256"]) is not {} oldSignal || signals[id] is not {} signal) reasons.Add("native_signal_unavailable");
                        else if (oldSignal != signal) reasons.Add("native_signal_changed");
                        if (limitedCoverage) reasons.Add("inventory_scope_limited");
                        if (!Objects(observed["files"]).Any(f => Str(f["role"]) == "primary")) reasons.Add("primary_dependency_unavailable");
                        if (observed["razor_render_uses"] != null) reasons.Add("render_dependencies_unavailable");
                        foreach (var (field, reason) in new[] { ("files", "file_dependency_changed"), ("decisive_ranges", "decisive_range_changed"),
                            ("references", "reference_dependency_changed") })
                            if (Objects(observed[field]).Any(r => Str(r["status"]) != "unchanged")) reasons.Add(reason);
                        if (prior["premises"] == null) reasons.Add("baseline_premises_unavailable");
                        else if (!Words(prior, "premises").ToHashSet(StringComparer.Ordinal).SetEquals(knowledge.Premises(subject)))
                            reasons.Add("review_premises_changed");
                    }
                }
            }

            bool changedPrimary = Str(subject["primary_location_fingerprint"]?["location"]?["path"]) is {} path && changedPaths.Contains(path);
            // Absence from a partial inventory does not establish that a relationship is new.
            bool inDelta = changedPrimary || fullBaseline && reasons.Contains("new_or_unmatched_review") ||
                reasons.Any(reason => reason is "subject_binding_changed" or "native_signal_changed" or
                    "file_dependency_changed" or "decisive_range_changed" or "reference_dependency_changed" or "review_premises_changed");
            if (inDelta) affected.Add(id);
            string nextAction = "retain";
            if (reasons.Count != 0)
            {
                bool priorDecision = observed != null || exact?["decision_id"] != null || candidates.Any(r => r["decision_id"] != null);
                nextAction = reasons.Contains("baseline_pending") ? "follow_up" : priorDecision ? "revalidate" : "initial_review";
                work.Add(id);
                queue[nextAction]!.AsArray().Add((JsonNode)id);
            }
            results.Add((JsonNode)new JsonObject { ["review_id"] = id, ["subject_key"] = key,
                ["disposition"] = reasons.Count == 0 ? "dependencies_unchanged" : "recheck", ["next_action"] = nextAction,
                ["reasons"] = JsonStrings(reasons), ["affected"] = inDelta,
                ["prior_review_id"] = Copy(prior?["review_id"]), ["prior_decision_id"] = Copy(prior?["decision_id"]),
                ["dependencies"] = Copy(observed) });
        }
        return new()
        {
            ["schema_version"] = 1, ["authority"] = "dependency_observations",
            ["baseline"] = Pick(baseline, "snapshot_id", "retained_snapshot", "batch", "repository", "stream", "deployment", "source_fingerprint",
                "inventory_fingerprint", "catalog_revision", "inventory_scope"),
            ["head"] = head, ["reviews"] = results, ["review_queue"] = queue, ["review_ids_to_recheck"] = JsonStrings(work),
            ["affected_review_ids"] = JsonStrings(affected), ["changed_paths"] = changes,
            ["unmatched_baseline_reviews"] = MapObjects(previous.Where(p => !matched.Contains(Str(p["review_id"])!))
                .Select(p => Pick(p, "review_id", "subject_key", "decision_id")))
        };
    }
}
