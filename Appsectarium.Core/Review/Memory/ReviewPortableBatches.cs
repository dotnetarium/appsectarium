using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private static JsonObject? ReadCaseBatches(SqliteCommand cmd, LocalSnapshot snapshot, string stream, string? deployment)
    {
        if (!HasMemoryTable(cmd, "dependency_batches")) return null;
        bool scoped = HasMemoryTable(cmd, "review_batch_deployments");
        string join = scoped ? "LEFT JOIN review_batch_deployments d ON d.batch_id=b.id" : "";
        string scope = scoped ? "COALESCE(d.deployment,'')" : "''";
        Bind(cmd, $"""
            SELECT b.id,b.inventory_fingerprint,b.generation,b.native_attempt FROM assessment_batches b
            JOIN dependency_batches deps ON deps.batch_id=b.id {join}
            WHERE b.snapshot_id=$p0 AND b.stream=$p1 AND {scope}=$p2 AND b.attempt_status IN ('finished','incomplete')
            ORDER BY b.id
            """, snapshot.Id, stream, deployment ?? "");
        var batches = new JsonArray();
        using (var rows = cmd.ExecuteReader())
            while (rows.Read()) batches.Add((JsonNode)new JsonObject { ["id"] = rows.GetString(0), ["inventory"] = rows.GetString(1),
                ["generation"] = rows.GetInt64(2), ["attempt"] = rows.GetString(3) });
        if (batches.Count == 0) return null;

        foreach (var batch in Objects(batches))
        {
            string id = Str(batch["id"])!;
            Bind(cmd, """
                SELECT a.decision_id FROM batch_assessments b JOIN assessments a ON a.id=b.assessment_id
                WHERE b.batch_id=$p0 ORDER BY a.decision_id
                """, id);
            var decisions = new JsonArray();
            using (var rows = cmd.ExecuteReader())
                while (rows.Read()) decisions.Add((JsonNode)rows.GetString(0));
            batch["decisions"] = decisions;

            Bind(cmd, """
                SELECT DISTINCT r.symbol,r.membership_sha256,r.inputs_sha256,r.member_count
                FROM batch_assessments b JOIN assessment_reference_dependencies d ON d.assessment_id=b.assessment_id
                JOIN snapshot_reference_observations r ON r.snapshot_id=d.snapshot_id AND r.symbol=d.symbol
                WHERE b.batch_id=$p0 AND r.snapshot_id=$p1 ORDER BY r.symbol
                """, id, snapshot.Id);
            var references = new JsonObject();
            using var referencesReader = cmd.ExecuteReader();
            while (referencesReader.Read()) references[referencesReader.GetString(0)] = new JsonObject
            {
                ["membership"] = referencesReader.GetString(1), ["inputs"] = referencesReader.GetString(2), ["count"] = referencesReader.GetInt64(3)
            };
            batch["references"] = references;
        }
        return new() { ["version"] = 1, ["batches"] = batches };
    }

    private static void RestoreCaseBatches(SqliteCommand cmd, LocalSnapshot current, JsonObject archive, string stream, string? deployment)
    {
        if (archive["native_delta"] is not JsonObject payload) return;
        var raw = JsonSerializer.SerializeToElement(payload, OutputContext.Default.JsonObject);
        ContractFields(raw, "version", "batches");
        Require(Number(raw, "version") == 1, "Unsupported portable native delta version");

        string source = Str(archive["source"]!["fingerprint"])!;
        var files = archive["source"]!["files"]!.AsObject();
        var snapshot = current with { Source = source, Files = files, Id = SnapshotIdentity(current.RepositoryId, source, files), Captured = null };
        var histories = Objects(archive["review_history"]).SelectMany(segment => Objects(segment["attempts"])
            .Select(a => (Attempt: a, Decisions: segment["decisions"]!))).ToLookup(p => Str(p.Attempt["attempt_id"]));
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in Array(raw, "batches"))
        {
            ContractFields(entry, "id", "inventory", "generation", "attempt", "decisions", "references");
            string id = Text(entry, "id"), inventory = Text(entry, "inventory"), attempt = Text(entry, "attempt");
            ulong generation = Number(entry, "generation");
            Require(ids.Add(id) && ValidPublishedHash(id) && ValidPublishedHash(inventory) && generation is > 0 and <= long.MaxValue,
                "Invalid or duplicate portable native batch");
            string[] decisionIds = Strings(entry, "decisions");
            var match = histories[attempt].FirstOrDefault(p => Num(p.Attempt["generation"]) == generation && Str(p.Attempt["status"]) is ("finished" or "incomplete") &&
                Str(p.Attempt["binding"]?["source_fingerprint"]) == source && Str(p.Attempt["binding"]?["inventory_input_fingerprint"]) == inventory &&
                Str(p.Attempt["binding"]?["deployment"]) == deployment && decisionIds.All(Words(p.Attempt, "admissions").ToHashSet(StringComparer.Ordinal).Contains));
            Require(match.Attempt != null, "Portable native batch refers to a different review attempt");
            var records = decisionIds.Select(decision => match.Decisions[decision]!.AsObject()).OrderBy(record =>
                LocalReviewState.Subject(record["identity"]!, record["assessment_context"], archive["deployment"]), StringComparer.Ordinal);
            var admission = new JsonObject { ["generation"] = generation, ["attempt"] = attempt, ["status"] = Copy(match.Attempt!["status"]),
                ["sharing"] = Copy(archive["sharing"]), ["deployment"] = Copy(archive["deployment"]), ["records"] = MapObjects(records.Select(r => r.DeepClone().AsObject())) };
            var bound = snapshot with { Inventory = inventory };
            Require(RetainedBatchId(bound, stream, admission) == id, "Portable native batch identity differs from its retained decisions");

            var references = new Dictionary<string, ReferenceSnapshot>(StringComparer.Ordinal);
            foreach (var item in Typed(entry, "references", JsonValueKind.Object).EnumerateObject())
            {
                ContractFields(item.Value, "membership", "inputs", "count");
                string membership = Text(item.Value, "membership"), inputs = Text(item.Value, "inputs");
                ulong count = Number(item.Value, "count");
                Require(ValidPublishedHash(membership) && ValidPublishedHash(inputs) && count <= (ulong)files.Count,
                    "Invalid portable native reference observation");
                references.Add(item.Name, new(membership, inputs, checked((int)count)));
            }
            WriteSnapshot(cmd, bound);
            RetainDecisions(cmd, bound, stream, admission, references);
        }
        Require(JsonNode.DeepEquals(payload, ReadCaseBatches(cmd, snapshot, stream, deployment)), "Portable native observations differ from the restored batch");
    }
}
