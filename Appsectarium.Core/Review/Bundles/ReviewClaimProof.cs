using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Unicode;
using Appsectarium.Reporting;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private const string ClaimProofBundlePrefix = "review-bundle-proof-";
    private static readonly string[] ClaimProofRoles = ["governing_conditions", "deciding_operations"];

    private static bool HasRecordedClaimProof(JsonNode record) => record["claim_proof"] != null || Flag(record["claim_proof_not_requested"]);

    private sealed class ClaimProofSources(string root)
    {
        private readonly Dictionary<string, (SourceText Source, string Digest)> files = new(StringComparer.Ordinal);

        internal (SourceText Source, string Digest) Read(string path)
        {
            Require(RelativeArtifactPath(path), "Invalid claim proof source path");
            if (files.TryGetValue(path, out var stored)) return stored;
            byte[] bytes = File.ReadAllBytes(ArtifactPath(root, path));
            Require(Utf8.IsValid(bytes), "Claim proof requires UTF-8 source");
            return files[path] = (new SourceText(path, bytes), Sha256(bytes));
        }
    }

    private static void AttachClaimProof(string root, string path, BundleItem[] items)
    {
        using var input = ParseIntake(ReadIntakeBytes(path, "Claim proof selection", MaxIntakeBytes));
        var selection = FindingContract.ReadReview(input.RootElement, "ClaimProofSelection");
        var byId = items.ToDictionary(i => i.Id, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sources = new ClaimProofSources(BoundRoot(root));
        foreach (var row in Objects(selection["reviews"]))
        {
            string id = Str(row["review_id"])!;
            if (!seen.Add(id) || !byId.TryGetValue(id, out var item))
                throw new InvalidDataException($"Claim proof names an unknown or repeated selected review {id}");

            var conditions = ExplicitRanges(row["governing_conditions"]);
            if (Objects(item.Review["facts"]).FirstOrDefault(f => Str(f["role"]) == BranchConditionRole) is {} branch)
                conditions.Insert(0, ReadProofLocation(branch["location"]!));
            Require(conditions.Count > 0, $"Claim proof for {id} requires an explicit governing condition when the bundle has no branch cue");
            var operations = ExplicitRanges(row["deciding_operations"]);
            operations.Insert(0, ReadProofLocation(item.Anchor["location"]!));
            item.Review["claim_proof"] = new JsonObject
            {
                ["governing_conditions"] = MapObjects(conditions.Distinct().Select(BindRange)),
                ["deciding_operations"] = MapObjects(operations.Distinct().Select(BindRange))
            };
        }
        Require(seen.Count > 0, "Claim proof selection is empty");

        List<Location> ExplicitRanges(JsonNode? rows)
        {
            var locations = new List<Location>();
            foreach (var reference in Objects(rows))
            {
                Require(locations.Count < 32, "Claim proof accepts at most 32 additional ranges per role");
                string file = Str(reference["path"])!;
                ulong first = Num(reference["start_line"])!.Value, last = Num(reference["end_line"])!.Value;
                Require(first > 0 && last >= first && last <= int.MaxValue && last - first < 400, "Invalid claim proof source range");
                var match = sources.Read(file).Source.Slice((int)first, (int)last, out bool clipped);
                Require(!clipped && match.LineRange?.EndLine == (int)last && !string.IsNullOrWhiteSpace(match.Text),
                    "Claim proof range is empty, clipped, or outside the source");
                locations.Add(match.Location);
            }
            return locations;
        }

        JsonObject BindRange(Location location)
        {
            var (source, digest) = sources.Read(location.Path);
            CheckProofLocation(source, location);
            return new() { ["location"] = JsonSerializer.SerializeToNode(location, OutputContext.Default.Location), ["source_sha256"] = digest };
        }
    }

    private static void AttachRestoredClaimProof(string root, JsonObject project, JobSelection selection, BundleItem[] items)
    {
        if (Str(project["memory"]?["reason"]) == "temporary_mode") return;
        var snapshot = CaptureSources(root, selection.Cache, selection.Fingerprint);
        using var memory = new MemoryReadScope();
        string? store = Str(project["memory_store"]);
        memory.Guard = LockKnowledgeStore(root, snapshot.Repository, ref store);
        if (!File.Exists(store)) return;
        memory.Open(store!);
        string? deployment = Str(project["deployment"]);
        var history = ReadCaseHistory(memory.Command!, snapshot.RepositoryId, Str(project["stream"])!, deployment);
        if (history == null) return;

        var saved = new Dictionary<string, JsonNode>(StringComparer.Ordinal);
        foreach (var segment in Objects(history["review_history"]))
            foreach (var attempt in Objects(segment["attempts"]).Where(a => Str(a["binding"]?["deployment"]) == deployment))
                foreach (string id in Words(attempt, "admissions"))
                {
                    var decision = segment["decisions"]![id]!;
                    if (Str(decision["bundle_fingerprint"])?.StartsWith(ClaimProofBundlePrefix, StringComparison.Ordinal) == true &&
                        !Flag(decision["claim_proof_not_requested"]))
                        saved[Str(decision["response"]!["review_id"])!] = decision;
                }

        var sources = new ClaimProofSources(root);
        foreach (var item in items)
        {
            if (item.Review["claim_proof"] != null || !saved.TryGetValue(item.Id, out var decision)) continue;
            Require(decision["claim_proof"] is JsonObject, $"Restored proof requirements unavailable for {item.Id}. Supply --claim-proof for this review");
            var subject = selection.Cache["identity_catalog"]!["subjects"]![item.Id];
            Require(Str(decision["source_fingerprint"]) == snapshot.Source &&
                Str(decision["inventory_input_fingerprint"]) == snapshot.Inventory && JsonNode.DeepEquals(subject, decision["identity"]),
                $"Restored claim proof has a different source or inventory for {item.Id}. Supply --claim-proof for this review");
            var proof = decision["claim_proof"]!;
            foreach (string role in ClaimProofRoles)
            {
                var ranges = Objects(proof[role]).ToArray();
                Require(ranges.Length is > 0 and <= 33, $"Invalid restored claim proof for {item.Id}");
                foreach (var range in ranges)
                {
                    var location = ReadProofLocation(range["location"]!);
                    var (source, digest) = sources.Read(location.Path);
                    Require(digest == Str(range["source_sha256"]), $"Restored claim proof source changed for {item.Id}: {location.Path}");
                    CheckProofLocation(source, location);
                }
            }
            Require(Objects(proof["deciding_operations"]).Any(r => JsonNode.DeepEquals(r["location"], item.Anchor["location"])),
                $"Restored claim proof does not bind the selected operation for {item.Id}");
            item.Review["claim_proof"] = Copy(proof);
        }
    }

    private static string? ClaimProofFingerprint(JsonObject bundle)
    {
        var claims = Objects(bundle["reviews"]).Where(r => r["claim_proof"] != null).OrderBy(r => Str(r["id"]), StringComparer.Ordinal).ToArray();
        if (claims.Length == 0) return null;
        var binding = Pick(bundle, "job_fingerprint", "review_kind", "part", "review_ids");
        binding["claims"] = MapObjects(claims.Select(r => Pick(r, "id", "claim_proof")));
        return EvidenceId.Hash(ClaimProofBundlePrefix, WireJson(binding));
    }

    private static void ValidateClaimProofFingerprint(JsonObject bundle)
    {
        string fingerprint = Str(bundle["bundle_fingerprint"])!;
        var expected = ClaimProofFingerprint(bundle);
        Require(expected == null ? !fingerprint.StartsWith(ClaimProofBundlePrefix, StringComparison.Ordinal) : expected == fingerprint,
            "Claim proof requirements do not match the bundle fingerprint");
    }

    private static Location ReadProofLocation(JsonNode location) => location.Deserialize(OutputContext.Default.Location)!;

    private static void CheckProofLocation(SourceText source, Location location)
    {
        int start = location.Start.ByteOffset, end = location.End.ByteOffset;
        Require(start >= 0 && end > start && end <= source.Bytes.Length && source.Locate(start, end) == location,
            $"Claim proof location does not match source in {location.Path}");
    }

    private static JsonObject ClaimProofView(JsonNode proof)
    {
        var result = new JsonObject();
        foreach (string role in ClaimProofRoles)
            result[role] = MapObjects(Objects(proof[role]).Select(range =>
            {
                var location = ReadProofLocation(range["location"]!);
                return new JsonObject { ["path"] = location.Path, ["start_line"] = location.Start.Line,
                    ["end_line"] = location.End.Line - (location.End.Column == 1 ? 1 : 0) };
            }));
        return result;
    }

    private static void CheckClaimProof(JsonObject result, JsonNode proof, ClaimProofSources? sources)
    {
        Require(sources != null, "Claim proof validation requires --source-root");
        string id = Str(result["review_id"])!;
        var trace = result["investigation"]!;
        var cited = Objects(trace["citations"]).Select(c => Str(c["artifact_id"])!).ToHashSet(StringComparer.Ordinal);
        var required = ClaimProofRoles.SelectMany(role => Objects(proof[role]).Select(range =>
            (Role: role, Location: ReadProofLocation(range["location"]!), Digest: Str(range["source_sha256"])))).ToArray();
        Require(ClaimProofRoles.All(role => required.Any(row => row.Role == role)), $"Incomplete claim proof requirements for {id}");
        var citedByPath = Objects(trace["decisive_artifacts"]).Where(a => cited.Contains(Str(a["artifact_id"])!))
            .ToLookup(a => Str(a["location"]!["path"])!, StringComparer.Ordinal);
        List<string> missing = [];
        foreach (var file in required.GroupBy(row => row.Location.Path, StringComparer.Ordinal))
        {
            var (source, digest) = sources!.Read(file.Key);
            var spans = citedByPath[file.Key].Select(artifact =>
            {
                var location = ReadProofLocation(artifact["location"]!);
                CheckProofLocation(source, location);
                string actual = source.Preview(location.Start.ByteOffset, location.End.ByteOffset, false);
                Require(actual.Replace("\r\n", "\n", StringComparison.Ordinal) == Str(artifact["excerpt"])!.Replace("\r\n", "\n", StringComparison.Ordinal),
                    $"Claim proof excerpt does not match its cited source location for {id}");
                return location;
            }).OrderBy(l => l.Start.ByteOffset).ToArray();
            foreach (var (role, location, expectedDigest) in file)
            {
                Require(digest == expectedDigest, $"Claim proof source changed for {id}: {file.Key}");
                CheckProofLocation(source, location);
                int covered = location.Start.ByteOffset;
                foreach (var span in spans)
                {
                    if (span.Start.ByteOffset > covered || covered >= location.End.ByteOffset) break;
                    covered = Math.Max(covered, span.End.ByteOffset);
                }
                if (covered < location.End.ByteOffset) missing.Add($"{role} at {file.Key}:{location.Start.Line}");
            }
        }
        Require(missing.Count == 0, $"Missing claim proof for {id}: {string.Join(", ", missing)}");
    }
}
