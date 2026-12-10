using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Core.Tests;

public sealed class ReviewPortableCaseTests
{
    [Theory]
    [InlineData(null)]
    [InlineData("staging")]
    public void RestoredCaseReplaysNativeDeltaAndClaimProof(string? deployment)
    {
        using var original = new TestRepository();
        using var relocated = new TestRepository();
        using var artifacts = new TestRepository();
        const string code = """
            export function preview(flag: boolean, text: string) {
                if (flag) {
                    document.body.textContent = text;
                } else {
                    document.body.innerHTML = text;
                }
            }
            """;
        original.Write("preview.ts", code);
        relocated.Write("preview.ts", code);
        (string Project, string Inventory, string Id) Prepare(string label, TestRepository repository, string store)
        {
            string inventory = Path.Combine(artifacts.Root, label);
            var receipt = ReviewBundles.CreateInventory(repository.Root, inventory, false, null, "fixture/portable-proof", null, out _);
            var overview = JsonNode.Parse(File.ReadAllText((string)receipt["inventory"]!))!;
            string id = (string)Assert.Single(overview["entries"]!.AsArray())!["review_id"]!;
            string project = (string)ReviewBundles.BindProject(repository.Root, inventory, "review", Path.Combine(artifacts.Root, store + "-journal"),
                Path.Combine(artifacts.Root, store + ".db"), null, deployment)["project_run"]!;
            return (project, inventory, id);
        }

        var first = Prepare("first", original, "original");
        var claim = ReviewBundles.StateCommand("state-claim", new() { ["--project-run"] = first.Project, ["--attempt-id"] = "first",
            ["--expected-generation"] = "0", ["--operation-key"] = "claim" });
        string owner = artifacts.Write("claim.json", claim.ToJsonString());
        var plan = ReviewBundles.StateTemplate("state-plan-template", new() { ["--project-run"] = first.Project, ["--policy"] = "comprehensive" });
        ReviewBundles.StateCommand("state-plan", new() { ["--project-run"] = first.Project, ["--claim"] = owner,
            ["--input"] = artifacts.Write("plan.json", plan.ToJsonString()), ["--operation-key"] = "plan" });

        string requirements = artifacts.Write("requirements.json", new JsonObject { ["reviews"] = new JsonArray(new JsonObject
        { ["review_id"] = first.Id, ["deciding_operations"] = new JsonArray(Cite(3)) }) }.ToJsonString());
        string run = Path.Combine(artifacts.Root, "run");
        ReviewBundles.BuildRun(original.Root, run, 0, false, 128_000, 5, null, new(first.Inventory, [first.Id], ClaimProof: requirements), null);
        string request = Request(run);
        string complete = Draft("complete", 2, 3, 5);
        ReviewBundles.FinalizeDraft(request, complete, artifacts.Root, original.Root, Path.Combine(run, "responses", Path.GetFileName(request)));
        var recorded = ReviewBundles.StateCommand("state-record", new() { ["--project-run"] = first.Project, ["--claim"] = owner,
            ["--run"] = run, ["--operation-key"] = "record" });
        string origin = (string)recorded["project_run"]!;
        var close = ReviewBundles.StateCommand("state-end", new() { ["--project-run"] = origin, ["--claim"] = owner,
            ["--status"] = "finished", ["--operation-key"] = "close" });
        string baseline = artifacts.Write("baseline.json", ReviewBundles.NativeDeltaBaseline(artifacts.Write("close.json", close.ToJsonString())).ToJsonString());
        var expected = ReviewBundles.NativeDelta(origin, baseline);
        Assert.NotEmpty(expected["reviews"]![0]!["dependencies"]!["references"]!.AsArray());

        var restored = Prepare("restored", relocated, "portable");
        string archive = Path.Combine(artifacts.Root, "case.json"), roundTrip = Path.Combine(artifacts.Root, "round-trip.json");
        ReviewBundles.PortableCase("memory-case-export", origin, archive);
        ReviewBundles.PortableCase("memory-case-restore", restored.Project, archive);
        Assert.True((bool?)ReviewBundles.PortableCase("memory-case-restore", restored.Project, archive)["replayed"]);
        ReviewBundles.PortableCase("memory-case-export", restored.Project, roundTrip);
        Assert.Equal(File.ReadAllBytes(archive), File.ReadAllBytes(roundTrip));
        Assert.True(JsonNode.DeepEquals(expected, ReviewBundles.NativeDelta(restored.Project, baseline)));

        string reopened = Path.Combine(artifacts.Root, "reopened");
        ReviewBundles.BuildRun(".", reopened, 0, false, 128_000, 5, null, new(ReviewIds: [restored.Id], ProjectRun: restored.Project), null);
        string review = Request(reopened);
        string answer = Path.Combine(artifacts.Root, "restored-answer.json");
        Assert.Contains("deciding_operations", Assert.Throws<InvalidDataException>(() =>
            ReviewBundles.FinalizeDraft(review, Draft("incomplete", 2, 5), artifacts.Root, relocated.Root, answer)).Message);
        ReviewBundles.FinalizeDraft(review, complete, artifacts.Root, relocated.Root, answer);

        string changed = code.Replace("innerHTML = text;", "innerHTML = text; // revised source", StringComparison.Ordinal);
        original.Write("preview.ts", changed);
        relocated.Write("preview.ts", changed);
        var originalHead = Prepare("original-head", original, "original");
        var restoredHead = Prepare("restored-head", relocated, "changed-portable");
        ReviewBundles.PortableCase("memory-case-restore", restoredHead.Project, archive);
        var actual = ReviewBundles.NativeDelta(restoredHead.Project, baseline);
        Assert.True(JsonNode.DeepEquals(ReviewBundles.NativeDelta(originalHead.Project, baseline), actual));
        Assert.NotEmpty(actual["review_ids_to_recheck"]!.AsArray());
        Assert.Equal(restored.Id, restoredHead.Id);
        string rebound = Path.Combine(artifacts.Root, "rebound");
        Assert.Contains("different source or inventory", Assert.Throws<InvalidDataException>(() =>
            ReviewBundles.BuildRun(".", rebound, 0, false, 128_000, 5, null, new(ReviewIds: [restoredHead.Id], ProjectRun: restoredHead.Project), null)).Message);
        ReviewBundles.BuildRun(".", rebound, 0, false, 128_000, 5, null,
            new(ReviewIds: [restoredHead.Id], ClaimProof: requirements, ProjectRun: restoredHead.Project), null);
        Assert.NotNull(ReviewBundles.View(Request(rebound), restoredHead.Id)["claim_proof"]);

        string Draft(string label, params int[] lines) => artifacts.Write(label + ".json", new JsonObject { ["results"] = new JsonArray(new JsonObject
        {
            ["review_id"] = first.Id, ["decision"] = "not_issue", ["confidence"] = "medium",
            ["summary"] = "Synthetic branch review.", ["reason"] = "Each operation is read under its governing branch.",
            ["evidence"] = new JsonArray(lines.Select(line => (JsonNode)Cite(line)).ToArray())
        }) }.ToJsonString());
        static string Request(string directory) => Assert.Single(Directory.GetFiles(Path.Combine(directory, "requests"), "*.json"));
        static JsonObject Cite(int line) => new() { ["path"] = "preview.ts", ["start_line"] = line, ["end_line"] = line };
    }

    [Fact]
    public void RestoredCaseRetainsHistoryAndStartsANewGeneration()
    {
        using var original = new TestRepository();
        using var relocated = new TestRepository();
        using var artifacts = new TestRepository();
        const string source = "internal static class Labels { internal static string Name => \"ready\"; }";
        original.Write("Labels.cs", source);
        relocated.Write("Labels.cs", source);

        string Prepare(string label, TestRepository repository)
        {
            string inventory = Path.Combine(artifacts.Root, label);
            ReviewBundles.CreateInventory(repository.Root, inventory, false, null, "fixture/portable", null, out _);
            return (string)ReviewBundles.BindProject(repository.Root, inventory, "review", Path.Combine(artifacts.Root, label + "-journal"),
                Path.Combine(artifacts.Root, label + ".db"), null)["project_run"]!;
        }

        string Start(string project, string label)
        {
            var claim = ReviewBundles.StateCommand("state-claim", new() { ["--project-run"] = project, ["--attempt-id"] = label,
                ["--expected-generation"] = "0", ["--operation-key"] = "claim" });
            Assert.Equal(1UL, (ulong)claim["result"]!["generation"]!);
            string claimFile = artifacts.Write(label + "-claim.json", claim.ToJsonString());
            var plan = ReviewBundles.StateTemplate("state-plan-template", new() { ["--project-run"] = project });
            ReviewBundles.StateCommand("state-plan", new() { ["--project-run"] = project, ["--claim"] = claimFile,
                ["--input"] = artifacts.Write(label + "-plan.json", plan.ToJsonString()), ["--operation-key"] = "plan" });
            return claimFile;
        }

        void Finish(string project, string claim)
        {
            var closed = ReviewBundles.StateCommand("state-end", new() { ["--project-run"] = project, ["--claim"] = claim,
                ["--status"] = "finished", ["--operation-key"] = "close" });
            Assert.Equal("retained", (string?)closed["memory"]!["status"]);
        }

        string origin = Prepare("original", original), destination = Prepare("relocated", relocated);
        Finish(origin, Start(origin, "original"));
        string archive = Path.Combine(artifacts.Root, "case.json"), exportedAgain = Path.Combine(artifacts.Root, "repeat.json");
        var saved = ReviewBundles.PortableCase("memory-case-export", origin, archive);
        var restored = ReviewBundles.PortableCase("memory-case-restore", destination, archive);
        Assert.Equal((string?)saved["archive_id"], (string?)restored["archive_id"]);
        Assert.True((bool?)ReviewBundles.PortableCase("memory-case-restore", destination, archive)["replayed"]);
        ReviewBundles.PortableCase("memory-case-export", destination, exportedAgain);
        Assert.Equal(File.ReadAllBytes(archive), File.ReadAllBytes(exportedAgain));
        var history = ReviewBundles.PortableCase("memory-case-history", destination, null);
        var segment = Assert.Single(history["review_history"]!.AsArray());
        Assert.Equal("original", (string?)Assert.Single(segment!["attempts"]!.AsArray())!["attempt_id"]);

        string owner = Start(destination, "relocated");
        var work = ReviewBundles.StateCommand("state-work", new() { ["--project-run"] = destination, ["--claim"] = owner })["payload"]!;
        Assert.Equal((string?)saved["archive_id"], (string?)work["knowledge"]!["restored_review_history"]!["archive_id"]);
        Assert.Empty(work["expected_parents"]!.AsObject());
        Finish(destination, owner);
    }
}
