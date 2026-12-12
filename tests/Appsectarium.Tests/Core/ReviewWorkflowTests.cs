using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Appsectarium.Testing;

namespace Appsectarium.Core.Tests;

public sealed class ReviewWorkflowTests
{
    [Fact]
    public void NativeDeltaRetainsEvidenceForMarkersCreatedAfterTheScan()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("BooksController.cs", """
            class BooksController {
                [HttpPost]
                public void Update(int id) {
                    Save(id);
                }
            }
            """);
        string inventory = Path.Combine(artifacts.Root, "inventory");
        string run = Path.Combine(artifacts.Root, "run");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        string project = (string)ReviewBundles.BindProject(source.Root, inventory, "main",
            Path.Combine(artifacts.Root, "journal"), Path.Combine(artifacts.Root, "memory.db"), null, null)["project_run"]!;
        var claim = ReviewBundles.StateCommand("state-claim", new() { ["--project-run"] = project,
            ["--attempt-id"] = "first", ["--expected-generation"] = "0", ["--operation-key"] = "claim" });
        string owner = artifacts.Write("claim.json", claim.ToJsonString());
        var plan = ReviewBundles.StateTemplate("state-plan-template", new() { ["--project-run"] = project, ["--policy"] = "comprehensive" });
        string id = (string)Assert.Single(plan["selected_review_ids"]!.AsArray())!;
        ReviewBundles.StateCommand("state-plan", new() { ["--project-run"] = project, ["--claim"] = owner,
            ["--input"] = artifacts.Write("plan.json", plan.ToJsonString()), ["--operation-key"] = "plan" });
        ReviewBundles.BuildRun(source.Root, run, 6, false, 128_000, 5, null, new(Inventory: inventory, ReviewIds: [id]), null);
        var record = ReviewBundles.StateCommand("state-record", new() { ["--project-run"] = project, ["--claim"] = owner,
            ["--run"] = run, ["--allow-partial"] = "true", ["--operation-key"] = "record" });
        project = (string)record["project_run"]!;
        var close = ReviewBundles.StateCommand("state-end", new() { ["--project-run"] = project, ["--claim"] = owner,
            ["--status"] = "finished", ["--operation-key"] = "end" });
        var baseline = ReviewBundles.NativeDeltaBaseline(artifacts.Write("close.json", close.ToJsonString()));
        Assert.Equal(64, ((string?)baseline["reviews"]![0]!["native_signal_sha256"])?.Length);
        var delta = ReviewBundles.NativeDelta(project, artifacts.Write("baseline.json", baseline.ToJsonString()));
        Assert.DoesNotContain("native_signal_unavailable", delta["reviews"]![0]!["reasons"]!.ToJsonString());
        Assert.Equal(id, (string?)Assert.Single(delta["review_ids_to_recheck"]!.AsArray()));
    }

    [Fact]
    public void WorkPackageRetainsApplicableKnowledgeAboveFormerByteLimit()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("first.ts", "export function first(v: string) { document.body.innerHTML = v; }");
        source.Write("second.ts", "export function second(v: string) { document.body.innerHTML = v; }");
        string inventory = Path.Combine(artifacts.Root, "inventory");
        string store = Path.Combine(artifacts.Root, "memory.db");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        string project = (string)ReviewBundles.BindProject(source.Root, inventory, "main",
            Path.Combine(artifacts.Root, "journal"), store, null, null)["project_run"]!;
        var plan = ReviewBundles.StateTemplate("state-plan-template", new() { ["--project-run"] = project, ["--policy"] = "value" });
        var ids = plan["selected_review_ids"]!.AsArray().Select(v => (string)v!).ToArray();
        Assert.Equal(2, ids.Length);

        const int knowledgeCount = 132;
        for (int i = 0; i < knowledgeCount; i++)
        {
            var draft = new JsonObject
            {
                ["key"] = $"observation-{i}", ["author"] = "team", ["origin"] = "source_observation",
                ["statement"] = new string('x', 2048), ["scope"] = new JsonObject { ["path"] = "first.ts" },
                ["source_paths"] = new JsonArray((JsonNode?)"first.ts")
            };
            ReviewBundles.KnowledgeOperation("memory-knowledge-put", source.Root, inventory, store,
                artifacts.Write($"observation-{i}.json", draft.ToJsonString()), null, null, null, false);
        }

        var claim = ReviewBundles.StateCommand("state-claim", new() { ["--project-run"] = project,
            ["--attempt-id"] = "value", ["--expected-generation"] = "0", ["--operation-key"] = "claim-value" });
        string owner = artifacts.Write("value-claim.json", claim.ToJsonString());
        ReviewBundles.StateCommand("state-plan", new() { ["--project-run"] = project, ["--claim"] = owner,
            ["--input"] = artifacts.Write("plan.json", plan.ToJsonString()), ["--operation-key"] = "plan-value" });

        var work = ReviewBundles.StateCommand("state-work", new() { ["--project-run"] = project, ["--claim"] = owner })["payload"]!;
        var knowledge = work["knowledge"]!;
        Assert.True(Encoding.UTF8.GetByteCount(knowledge.ToJsonString()) > 256 * 1024);
        Assert.Equal(knowledgeCount, knowledge["items"]!.AsArray().Count);
        var linked = Assert.Single(knowledge["by_review"]!.AsObject());
        Assert.Equal(knowledgeCount, linked.Value!.AsArray().Count);

        string otherId = Assert.Single(ids, id => id != linked.Key);
        var scoped = ReviewBundles.StateCommand("state-work", new() { ["--project-run"] = project, ["--claim"] = owner,
            ["--review-ids"] = otherId })["payload"]!;
        Assert.Null(scoped["knowledge"]);
    }

    [Fact]
    public void LookupScopeFollowsTheDecidingFact()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("token.ts", """
            export function makeVerificationToken() {
                const verificationToken = Math.random().toString();
                return verificationToken;
            }
            """);
        source.Write("cors.ts", """
            import cors from 'cors';
            export const middleware = cors({ origin: true, credentials: true });
            """);

        string output = Path.Combine(artifacts.Root, "bundles");
        ReviewBundles.BuildRun(source.Root, output, 0, false, 128_000, 5, null, default, null);
        var requests = Directory.GetFiles(Path.Combine(output, "requests"), "*.json")
            .Select(path => (Path: path, Review: Assert.Single(JsonNode.Parse(File.ReadAllText(path))!["reviews"]!.AsArray())!))
            .ToArray();
        var application = Assert.Single(requests, item => item.Path.Contains("random-generation", StringComparison.Ordinal));
        var investigation = application.Review["investigation"]!;
        Assert.Contains("proxy or gateway", (string)Assert.Single(investigation["missing_facts"]!.AsArray())!);
        Assert.Equal("investigation", (string?)investigation["readiness"]);
        Assert.Null(investigation["blockers"]);
        string id = (string)application.Review["id"]!;
        var card = ReviewBundles.View(application.Path, id);
        Assert.Equal("token.ts", (string?)card["suggested_lookups"]![0]!["arguments"]!["path"]);
        var sweep = Assert.Single(ReviewBundles.View(application.Path, null)["reviews"]!.AsArray())!;
        Assert.True(JsonNode.DeepEquals(card["suggested_lookups"], sweep["suggested_lookups"]));

        var deployed = Assert.Single(requests, item => (string?)item.Review["id"] != id).Review["investigation"]!;
        Assert.Equal("blocked", (string?)deployed["readiness"]);
        Assert.Single(deployed["blockers"]!.AsArray());
        Assert.Null(deployed["lookup_requests"]);
    }

    [Fact]
    public void StateStatusReportsGenerationZeroBeforeClaimWithoutCreatingJournal()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Policy.cs", "class Policy { }");
        string inventory = Path.Combine(artifacts.Root, "inventory");
        string store = Path.Combine(artifacts.Root, "state");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, "fixture/startup", null, out _);
        string project = (string)ReviewBundles.BindProject(source.Root, inventory, "first", store, null, null)["project_run"]!;
        var empty = ReviewBundles.StateCommand("state-status", new() { ["--project-run"] = project });
        Assert.Equal(0UL, (ulong?)empty["generation"]);
        Assert.Equal("unclaimed", (string?)empty["attempt_status"]);
        Assert.False((bool)empty["completion"]!["verification_complete"]!);
        Assert.False(Directory.Exists(store));

        ReviewBundles.StateCommand("state-claim", new()
        {
            ["--project-run"] = project, ["--expected-generation"] = "0", ["--attempt-id"] = "first",
            ["--operation-key"] = "claim-first"
        });
        Assert.Equal(1UL, (ulong?)ReviewBundles.StateCommand("state-status", new() { ["--project-run"] = project })["generation"]);
        var another = ReviewBundles.StateCommand("state-status", new()
        {
            ["--store"] = store, ["--repository-key"] = "fixture/startup", ["--stream"] = "second"
        });
        Assert.Equal(0UL, (ulong?)another["generation"]);
        Assert.Equal(1UL, (ulong?)another["sequence"]);
    }

    [Fact]
    public void ClaimProofRequiresTheConditionAndEveryOperationForASettledVerdict()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        const string path = "preview.ts";
        const string code = "export function preview(flag: boolean, text: string) {\r\n" +
            "    if (flag) {\r\n" + "        document.body.textContent = text;\r\n" + "    } else {\r\n" +
            "        document.body.innerHTML = text;\r\n" + "    }\r\n" + "}\r\n";
        source.Write(path, code);
        string inventory = Path.Combine(artifacts.Root, "inventory");
        var receipt = ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var overview = JsonNode.Parse(File.ReadAllText((string)receipt["inventory"]!))!;
        string id = (string)Assert.Single(overview["entries"]!.AsArray())!["review_id"]!;
        string proof = artifacts.Write("proof.json", new JsonObject
        {
            ["reviews"] = new JsonArray(new JsonObject { ["review_id"] = id, ["deciding_operations"] = new JsonArray(Cite(3)) })
        }.ToJsonString());
        string output = Path.Combine(artifacts.Root, "bundle");
        ReviewBundles.BuildRun(source.Root, output, 0, false, 128_000, 5, null,
            new BundleOptions(Inventory: inventory, ReviewIds: [id], ClaimProof: proof), null);
        string request = Assert.Single(Directory.GetFiles(Path.Combine(output, "requests"), "*.json"));
        var card = ReviewBundles.View(request, id)["claim_proof"]!;
        Assert.Equal(2, (int?)Assert.Single(card["governing_conditions"]!.AsArray())!["start_line"]);
        Assert.Equal([5, 3], card["deciding_operations"]!.AsArray().Select(r => (int)r!["end_line"]!));

        string response = Path.Combine(artifacts.Root, "response.json");
        string Finalize(string verdict, params int[] lines)
        {
            var row = new JsonObject { ["review_id"] = id, ["decision"] = verdict, ["confidence"] = "medium",
                ["summary"] = "Review the branch operands.", ["reason"] = "The two operations have separate branches.",
                ["evidence"] = new JsonArray(lines.Select(line => (JsonNode)Cite(line)).ToArray()) };
            if (verdict == "needs_review") row["checks"] = new JsonArray((JsonNode)"Read the deciding source.");
            string draft = artifacts.Write("draft.json", new JsonObject { ["results"] = new JsonArray(row) }.ToJsonString());
            ReviewBundles.FinalizeDraft(request, draft, artifacts.Root, source.Root, response);
            return response;
        }
        Assert.Contains("governing_conditions", Assert.Throws<InvalidDataException>(() => Finalize("not_issue", 3, 5)).Message);
        Assert.Contains("deciding_operations", Assert.Throws<InvalidDataException>(() => Finalize("not_issue", 2, 5)).Message);
        Assert.False(File.Exists(response));
        Assert.Equal(1, (int?)ReviewBundles.Triage(request, Finalize("needs_review"), source.Root, true)["needs_review_count"]);
        Assert.Equal(1, (int?)ReviewBundles.Triage(request, Finalize("not_issue", 2, 3, 5), source.Root, true)["not_issue_count"]);

        var changed = JsonNode.Parse(File.ReadAllText(request))!;
        changed["reviews"]![0]!.AsObject().Remove("claim_proof");
        string tampered = artifacts.Write("tampered.json", changed.ToJsonString());
        Assert.Contains("bundle fingerprint", Assert.Throws<InvalidDataException>(() => ReviewBundles.Triage(tampered, response, source.Root, true)).Message);
        source.Write(path, code + "// changed\r\n");
        Assert.Contains("source changed", Assert.Throws<InvalidDataException>(() => ReviewBundles.Triage(request, response, source.Root, true)).Message);

        static JsonObject Cite(int line) => new() { ["path"] = path, ["start_line"] = line, ["end_line"] = line };
    }

    [Fact]
    public void ReviewSweepSharesCatalogQuestionsAcrossMatchingReviews()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Catalog.cs", """
            using System.Data.SqlClient;
            using Microsoft.AspNetCore.Mvc;
            class Catalog : ControllerBase {
                [HttpGet] public object Read([FromQuery] string query) => new SqlCommand(query);
                [HttpGet] public object Find([FromQuery] string query) => new SqlCommand(query);
            }
            """);
        string output = Path.Combine(artifacts.Root, "run");
        var manifest = ReviewBundles.BuildRun(source.Root, output, 6, false, 128_000, 5, null, default, null);
        Assert.Equal(2, (int?)manifest["review_count"]);
        string request = Assert.Single(Directory.GetFiles(Path.Combine(output, "requests"), "*.json"));
        var sweep = ReviewBundles.View(request, null);
        var question = Assert.Single(sweep["questions"]!.AsArray())!;
        string? control = CatalogPack.Current.Read("questions.json").GetProperty("controls").GetProperty("DatabaseQuery").GetString();
        Assert.Single(question["open_questions"]!.AsArray(), item => (string?)item == control);
        var reviews = sweep["reviews"]!.AsArray();
        Assert.Equal(2, reviews.Count);
        Assert.All(reviews, review =>
        {
            Assert.Equal((string?)question["id"], (string?)review!["question_id"]);
            Assert.Null(review!["open_questions"]);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("staging")]
    public void ClosedManualValuePlanExtendsOnceAndKeepsItsOriginalReceipt(string? deployment)
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("first.ts", "export function first(v: string) { document.body.innerHTML = v; }");
        source.Write("second.ts", "export function second(v: string) { document.body.innerHTML = v; }");
        string inventory = Path.Combine(artifacts.Root, "inventory");
        string run = Path.Combine(artifacts.Root, "bundles");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        string project = (string)ReviewBundles.BindProject(source.Root, inventory, "main",
            Path.Combine(artifacts.Root, "journal"), Path.Combine(artifacts.Root, "memory.db"), null, deployment)["project_run"]!;
        var plan = ReviewBundles.StateTemplate("state-plan-template", new() { ["--project-run"] = project, ["--policy"] = "value" });
        var ids = plan["selected_review_ids"]!.AsArray().Select(v => (string)v!).ToArray();
        Assert.Equal(2, ids.Length);
        plan["selected_review_ids"]!.AsArray().RemoveAt(1);
        plan["deferred_review_ids"]![ids[1]] = "Deferred until Comprehensive.";
        var claim = ReviewBundles.StateCommand("state-claim", new() { ["--project-run"] = project,
            ["--attempt-id"] = "value", ["--expected-generation"] = "0", ["--operation-key"] = "claim-value" });
        string owner = artifacts.Write("value-claim.json", claim.ToJsonString());
        ReviewBundles.StateCommand("state-plan", new() { ["--project-run"] = project, ["--claim"] = owner,
            ["--input"] = artifacts.Write("plan.json", plan.ToJsonString()), ["--operation-key"] = "plan-value" });

        string Close(string claimFile, string stage, string[] selected)
        {
            var work = ReviewBundles.StateCommand("state-work", new() { ["--project-run"] = project, ["--claim"] = claimFile });
            Assert.False(work["payload"]!.AsObject().ContainsKey("runtime"));
            Assert.Equal(stage, (string?)work["payload"]!["policy"]);
            Assert.Equal(deployment, (string?)work["payload"]!["deployment"]);
            Assert.Equal(selected, work["payload"]!["planned_review_ids"]!.AsArray().Select(id => (string)id!));
            string directory = Path.Combine(run, stage);
            Directory.CreateDirectory(run);
            ReviewBundles.BuildRun(source.Root, directory, 6, false, 128_000, 5, null, new(Inventory: inventory, ReviewIds: selected), null);
            var record = ReviewBundles.StateCommand("state-record", new() { ["--project-run"] = project, ["--claim"] = claimFile,
                ["--run"] = directory, ["--allow-partial"] = "true", ["--operation-key"] = "record-" + stage });
            project = (string)record["project_run"]!;
            var close = ReviewBundles.StateCommand("state-end", new() { ["--project-run"] = project, ["--claim"] = claimFile,
                ["--status"] = "finished", ["--operation-key"] = "close-" + stage });
            Assert.Equal(deployment, (string?)close["result"]!["deployment"]);
            return artifacts.Write(stage + "-close.json", close.ToJsonString());
        }

        JsonObject Extend(string receipt, string attempt) => ReviewBundles.StateCommand("state-claim",
            new() { ["--close-receipt"] = receipt, ["--policy"] = "comprehensive", ["--attempt-id"] = attempt, ["--operation-key"] = attempt });

        string value = Close(owner, "value", [ids[0]]);
        var exported = ReviewBundles.ExportClosedMemory(value);
        Assert.Equal(deployment, (string?)exported["deployment"]);
        var deltaBaseline = ReviewBundles.NativeDeltaBaseline(value);
        Assert.Equal((string?)exported["batch"], (string?)deltaBaseline["batch"]);
        Assert.Equal(deployment, (string?)deltaBaseline["deployment"]);
        Assert.Equal(ids.Order(StringComparer.Ordinal), deltaBaseline["reviews"]!.AsArray().Select(r => (string)r!["review_id"]!));
        string deltaPath = artifacts.Write("native-delta.json", deltaBaseline.ToJsonString());
        Assert.Equal(ids.Order(StringComparer.Ordinal), ReviewBundles.NativeDelta(project, deltaPath)["reviews"]!.AsArray()
            .Select(r => (string)r!["review_id"]!));
        Assert.True(JsonNode.DeepEquals(exported,
            ReviewBundles.ExportClosedMemory(value, Path.Combine(source.Root, "."))));
        var wrongCheckout = Assert.Throws<InvalidDataException>(() => ReviewBundles.ExportClosedMemory(value, artifacts.Root));
        Assert.Equal("Publication checkout differs from the closed project", wrongCheckout.Message);
        var before = File.ReadAllBytes(value);
        var extension = Extend(value, "extend");
        Assert.True(JsonNode.DeepEquals(extension["result"], Extend(value, "extend")["result"]));
        string broader = Close(artifacts.Write("broader-claim.json", extension.ToJsonString()), "comprehensive", ids);
        Assert.Equal(before, File.ReadAllBytes(value));
        var refusal = Assert.Throws<InvalidDataException>(() => Extend(broader, "twice"));
        Assert.Equal("Comprehensive continuation requires a closed full-repository Value plan", refusal.Message);
    }

    [Fact]
    public void FastReceiptCompletesOnlyItsNominationsAndPreservesTheParentPlan()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("first.ts", "export function first(v: string) { document.body.innerHTML = v; }");
        source.Write("second.ts", "export function second(v: string) { document.body.innerHTML = v; }");
        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        string project = (string)ReviewBundles.BindProject(source.Root, inventory, "audit",
            Path.Combine(artifacts.Root, "journal"), Path.Combine(artifacts.Root, "memory.db"), null)["project_run"]!;
        var plan = ReviewBundles.StateTemplate("state-plan-template", new() { ["--project-run"] = project, ["--policy"] = "comprehensive" });
        string[] ids = plan["selected_review_ids"]!.AsArray().Select(id => (string)id!).ToArray();
        Assert.Equal(2, ids.Length);

        string Save(string name, JsonNode node) => artifacts.Write(name, node.ToJsonString());
        JsonObject Command(string command, params (string Option, string Value)[] pairs)
        {
            var options = pairs.ToDictionary(p => p.Option, p => p.Value, StringComparer.Ordinal);
            if (!options.ContainsKey("--close-receipt")) options.Add("--project-run", project);
            return ReviewBundles.StateCommand(command, options);
        }
        string Run(string label, string[] selected)
        {
            string directory = Path.Combine(artifacts.Root, label);
            ReviewBundles.BuildRun(source.Root, directory, 6, false, 128_000, 5, null,
                new(Inventory: inventory, ReviewIds: selected), null);
            foreach (string request in Directory.GetFiles(Path.Combine(directory, "requests"), "*.json"))
            {
                var reviewIds = JsonNode.Parse(File.ReadAllText(request))!["review_ids"]!.AsArray();
                var results = new JsonArray();
                foreach (var review in reviewIds)
                {
                    bool pending = (string?)review != ids[0];
                    results.Add(new JsonObject
                    {
                        ["review_id"] = (string?)review, ["decision"] = pending ? "needs_review" : "not_issue",
                        ["confidence"] = "medium", ["summary"] = "Recorded fixture disposition.",
                        ["reason"] = "Synthetic fixture for the claim lifecycle.",
                        ["checks"] = pending ? new JsonArray((JsonNode)"Verify the configured owner.") : new JsonArray(),
                        ["evidence"] = new JsonArray()
                    });
                }
                string draft = Save(label + "-" + Path.GetFileName(request), new JsonObject { ["results"] = results });
                ReviewBundles.FinalizeDraft(request, draft, artifacts.Root, source.Root,
                    Path.Combine(directory, "responses", Path.GetFileName(request)));
            }
            return directory;
        }
        string Close(string label, string owner, JsonObject admitted)
        {
            project = (string)admitted["project_run"]!;
            return Save(label + "-close.json", Command("state-end", ("--claim", owner),
                ("--status", "finished"), ("--operation-key", "close-" + label)));
        }
        JsonObject Fast(string receipt, string selection) => Command("state-claim",
            ("--close-receipt", receipt), ("--fast-review-ids", selection), ("--attempt-id", "fast"), ("--operation-key", "claim-fast"));

        string first = Save("first-claim.json", Command("state-claim", ("--attempt-id", "first"),
            ("--expected-generation", "0"), ("--operation-key", "claim-first")));
        Command("state-plan", ("--claim", first), ("--input", Save("plan.json", plan)), ("--operation-key", "plan-first"));
        string baseline = Run("baseline", ids);
        string closed = Close("first", first, Command("state-record", ("--claim", first), ("--run", baseline),
            ("--operation-key", "record-first")));
        var original = File.ReadAllBytes(closed);
        Assert.False((bool)Command("state-status")["completion"]!["verification_complete"]!);
        Assert.Throws<InvalidDataException>(() => Fast(closed, ""));
        Assert.Throws<InvalidDataException>(() => Fast(closed, "unadmitted"));
        Assert.Throws<InvalidDataException>(() => Fast(closed, string.Join(',', ids[0], ids[0])));

        var fast = Fast(closed, ids[0]);
        Assert.True(JsonNode.DeepEquals(fast["result"], Fast(closed, ids[0])["result"]));
        string owner = Save("fast-claim.json", fast);
        var work = Command("state-work", ("--claim", owner));
        Assert.Equal(ids[0], (string?)Assert.Single(work["payload"]!["planned_review_ids"]!.AsArray()));
        Assert.Throws<InvalidDataException>(() => Command("state-work", ("--claim", owner), ("--review-ids", ids[1])));
        var open = Command("state-status")["completion"]!;
        Assert.Equal("fast", (string?)open["audit_mode"]);
        Assert.Equal(ids[0], (string?)Assert.Single(open["missing_or_conflicting_review_ids"]!.AsArray()));
        Assert.Throws<InvalidDataException>(() => Command("state-record", ("--claim", owner), ("--run", baseline),
            ("--operation-key", "outside-fast")));

        string run = Run("one-nomination", [ids[0]]);
        string child = (string)Assert.Single(ReviewBundles.FindingReport(run, null, source.Root, false, false, null)
            ["decision_records"]!.AsArray())!["decision_id"]!;
        var record = new List<(string Option, string Value)> { ("--claim", owner), ("--run", run),
            ("--work-package", Save("fast-work.json", work)), ("--operation-key", "record-fast") };
        string parent = (string)Assert.Single(work["payload"]!["expected_parents"]![ids[0]]!.AsArray())!;
        if (child != parent)
            record.Add(("--supersessions", Save("fast-lineage.json", new JsonArray(new JsonObject
            {
                ["decision_id"] = child, ["parents"] = new JsonArray((JsonNode)parent), ["reason"] = "Revalidated the nominated fixture."
            }))));
        string fastClose = Close("fast", owner, Command("state-record", record.ToArray()));
        var completion = Command("state-status")["completion"]!;
        Assert.Equal("complete", (string?)completion["status"]);
        Assert.Equal(1, (int?)completion["selected_review_count"]);
        Assert.Empty(completion["missing_or_conflicting_review_ids"]!.AsArray());
        Assert.True((bool)completion["verification_complete"]!);
        Assert.Equal(original, File.ReadAllBytes(closed));

        string full = Save("full-claim.json", Command("state-claim", ("--close-receipt", fastClose),
            ("--attempt-id", "full"), ("--operation-key", "claim-full")));
        var fullWork = Command("state-work", ("--claim", full))["payload"]!;
        Assert.Equal(ids, fullWork["planned_review_ids"]!.AsArray().Select(id => (string)id!));
        Assert.Single(fullWork["expected_parents"]![ids[1]]!.AsArray());
    }

    [Fact]
    public void HandoffQueuePreservesIndividualDecisionsAndExistingGroups()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("Route.cs", """
            using Microsoft.AspNetCore.Mvc;
            public record Filter(string Title, string Label);
            public class RouteController(Left l, Right r, Maybe m) : ControllerBase {
                [HttpGet] public void Run([FromQuery] Filter a, [FromQuery] Filter b) {
                    l.Run(a.Title);
                    r.Run(a.Title);
                    l.Run(a.Label);
                    l.Run(b.Title);
                    m.Run(a.Title);
                }
            }
            """);
        source.Write("Helpers.cs", """
            public class Left(Report report) { public void Run(string text) => report.Show(text); }
            public class Right(Report report) { public void Run(string text) => report.Show(text); }
            public class Maybe(Report report) {
                public void Run(string text) { if (text == "") text = "fixed"; report.Show(text); }
            }
            """);
        source.Write("Report.cs", """
            using Microsoft.Extensions.Logging;
            public class Report(ILogger<Report> log) {
                public void Show(string message) => log.LogWarning(message);
            }
            """);
        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var original = ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive"));
        var ids = original["entries"]!.AsArray().Select(e => (string)e!["review_id"]!).Order().ToArray();
        Assert.Equal(5, ids.Length);
        var implementation = ReviewBundles.InventoryList(inventory, new(Grouping: "implementation"));
        var contract = ReviewBundles.InventoryList(inventory, new(Grouping: "contract"));
        JsonObject Queue(string selection, string? ledger = null, ulong offset = 0, ulong limit = 50) =>
            ReviewBundles.InventoryList(inventory, new(Selection: selection, Grouping: "handoff", Ledger: ledger, Offset: offset, Limit: limit));

        var page = Queue("comprehensive", limit: 1);
        Assert.Equal(4, (int)page["group_count"]!);
        Assert.Equal(5, (int)page["matching_review_count"]!);
        var pair = Assert.Single(page["groups"]!.AsArray())!;
        Assert.False((bool)pair["verified"]!);
        Assert.Equal(2, (int)pair["hops"]!);
        string first = (string)pair["representative_review_id"]!;
        string second = (string)pair["review_ids"]![1]!;
        Assert.NotEqual(first, second);
        var rest = Queue("comprehensive", offset: (ulong)page["next_offset"]!);
        Assert.Equal(ids, page["groups"]!.AsArray().Concat(rest["groups"]!.AsArray())
            .SelectMany(g => g!["review_ids"]!.AsArray()).Select(x => (string)x!).Order());
        Assert.Empty(Queue("value")["groups"]!.AsArray());
        Assert.Equal(5, (int)Queue("deferred")["matching_review_count"]!);

        var summary = JsonNode.Parse(File.ReadAllText(Path.Combine(inventory, "inventory.json")))!;
        string Ledger(string decision) => artifacts.Write("ledger.json", new JsonObject
        {
            ["schema_version"] = "2", ["source_fingerprint"] = (string)summary["source_fingerprint"]!,
            ["input_fingerprint"] = (string)summary["input_fingerprint"]!, ["inventory_count"] = ids.Length,
            ["reviewed"] = new JsonObject { [first] = decision }, ["conflicts"] = new JsonArray()
        }.ToJsonString());
        var pending = Queue("comprehensive", Ledger("not_issue"));
        Assert.Equal(ids.Where(id => id != first), pending["groups"]!.AsArray()
            .SelectMany(g => g!["review_ids"]!.AsArray()).Select(x => (string)x!).Order());
        var reopened = Queue("value", Ledger("needs_review"));
        Assert.Contains(reopened["groups"]!.AsArray(), g => (string?)g!["representative_review_id"] == second);
        Assert.True(JsonNode.DeepEquals(original, ReviewBundles.InventoryList(inventory, new(Selection: "comprehensive"))));
        Assert.True(JsonNode.DeepEquals(implementation, ReviewBundles.InventoryList(inventory, new(Grouping: "implementation"))));
        Assert.True(JsonNode.DeepEquals(contract, ReviewBundles.InventoryList(inventory, new(Grouping: "contract"))));
        foreach (string id in new[] { first, second })
        {
            var manifest = ReviewBundles.BuildRun(source.Root, Path.Combine(artifacts.Root, id), 4, false, 128_000, 5, null,
                new(Inventory: inventory, ReviewIds: [id]), null);
            Assert.Equal(1, (int)manifest["review_count"]!);
        }
    }

    [Fact]
    public void ReviewPaginationPreservesTotalAndStableIds()
    {
        using var repo = new TestRepository();
        repo.Write("first.ts", "export function first(text: string) { document.body.innerHTML = text; }");
        repo.Write("second.ts", "export function second(text: string) { document.body.innerHTML = text; }");

        var complete = repo.Reviews();
        var firstPage = repo.Reviews(limit: 1);
        var secondPage = repo.Reviews(limit: 1, offset: 1);
        var ids = complete["observation_reviews"]!.AsArray().Select(Id).ToArray();

        Assert.Equal(2, ids.Length);
        Assert.Equal(2, (int?)firstPage["total_reviews"]);
        Assert.Equal(2, (int?)secondPage["total_reviews"]);
        Assert.Equal(ids[0], Id(Assert.Single(firstPage["observation_reviews"]!.AsArray())));
        Assert.Equal(ids[1], Id(Assert.Single(secondPage["observation_reviews"]!.AsArray())));

        static string? Id(JsonNode? review) => (string?)review?["id"];
    }

    [Fact]
    public void SavedInventoryBuildsAReadableBundleForTheSelectedReview()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("preview.ts", "export function preview(text: string) { document.body.innerHTML = text; }");
        string inventory = Path.Combine(artifacts.Root, "inventory");
        string output = Path.Combine(artifacts.Root, "run");

        var receipt = ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var stored = JsonNode.Parse(File.ReadAllText((string)receipt["inventory"]!))!;
        string id = (string)Assert.Single(stored["entries"]!.AsArray())!["review_id"]!;
        BundleOptions options = new(Inventory: inventory, ReviewIds: [id]);
        ReviewBundles.BuildRun(source.Root, output, 6, false, 128_000, 5, null, options, null);

        string request = Assert.Single(Directory.GetFiles(Path.Combine(output, "requests"), "*.json"));
        var list = ReviewBundles.List(request);
        Assert.Equal([id], list.ReviewIds);
        Assert.Equal(1, list.ReviewCount);
        Assert.NotEmpty(ReviewBundles.View(request, id));
        Assert.Throws<InvalidDataException>(() => ReviewBundles.View(request, "review-unknown"));
    }

    [Fact]
    public void SelectedOperationShowsItsNearestIfBranchInCardAndSweep()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("preview.ts", """
            export function preview(enabled: boolean, alternate: boolean, text: string) {
                if (enabled) {
                    if (alternate) {
                        document.body.innerHTML = text;
                    }
                    const callback = () => {
                        document.head.innerHTML = text;
                    };
                } else {
                    document.body.innerHTML = text;
                }
                if (document.body.innerHTML = text) {
                    return;
                }
                document.body.innerHTML = text;
            }
            """);
        string output = Path.Combine(artifacts.Root, "run");
        ReviewBundles.BuildRun(source.Root, output, 0, false, 128_000, 10, null, default, null);
        string request = Assert.Single(Directory.GetFiles(Path.Combine(output, "requests"), "*.json"));
        var sweep = ReviewBundles.View(request, null);
        var reviews = sweep["reviews"]!.AsArray().ToDictionary(r => (int)r!["anchor"]!["location"]!["start_line"]!);

        AssertBranch(4, 3, "then", "(alternate)");
        AssertBranch(10, 2, "else", "(enabled)");
        foreach (int line in new[] { 7, 12, 15 }) Assert.Null(reviews[line]!["enclosing_if_branch"]);

        void AssertBranch(int operation, int condition, string branch, string excerpt)
        {
            var cue = reviews[operation]!["enclosing_if_branch"]!;
            Assert.Equal(branch, (string?)cue["branch"]);
            Assert.Equal(condition, (int?)cue["condition"]!["location"]!["start_line"]);
            Assert.Equal(excerpt, (string?)cue["condition"]!["excerpt"]);
            Assert.Equal(operation, (int?)cue["operation"]!["start_line"]);
            var card = ReviewBundles.View(request, (string)reviews[operation]!["review_id"]!);
            Assert.True(JsonNode.DeepEquals(cue, card["enclosing_if_branch"]));
        }
    }

    [Fact]
    public void SourceAdmittedMiddlewareQuestionRetainsConditionOutsideOperationExcerpt()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        string text = """
            var app = builder.Build();
            if (!app.Environment.IsDevelopment())
            {
                // Production middleware registration.
                app.UseHsts();
            }
            """;
        source.Write("Program.cs", text);
        string inventory = Path.Combine(artifacts.Root, "inventory");
        ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var plan = ReviewBundles.SourcePlan(source.Root, inventory, [], false);
        string assignment = (string)Assert.Single(plan["assignments"]!.AsArray())!["id"]!;
        var proposal = JsonNode.Parse($$$"""
            {
              "key": "hsts-registration", "assignment_id": "{{{assignment}}}", "capability": "http_header_output",
              "cwes": ["CWE-319"], "question": "Which environment registers HSTS?",
              "mechanism": "Inspect the conditional middleware registration.", "consequence": "Strict transport policy varies by environment.",
              "priority": "comprehensive",
              "anchor": {"path": "Program.cs", "start_line": 5, "end_line": 5, "quote": "app.UseHsts();"},
              "evidence": [{"path": "Program.cs", "start_line": 2, "end_line": 2, "quote": "!app.Environment.IsDevelopment()"}]
            }
            """)!;
        string admission = artifacts.Write("admission.json", new JsonObject
        {
            ["plan"] = plan, ["inspected"] = new JsonArray(), ["proposals"] = new JsonArray(proposal)
        }.ToJsonString());
        string admittedInventory = Path.Combine(artifacts.Root, "admitted");
        var receipt = ReviewBundles.SourceCheck(source.Root, inventory, admission, null, admittedInventory);
        string id = (string)Assert.Single(receipt["mapping"]!.AsObject()).Value!;
        string output = Path.Combine(artifacts.Root, "run");
        ReviewBundles.BuildRun(source.Root, output, 0, false, 128_000, 5, null,
            new BundleOptions(Inventory: admittedInventory, ReviewIds: [id]), null);

        string request = Assert.Single(Directory.GetFiles(Path.Combine(output, "requests"), "*.json"));
        var card = ReviewBundles.View(request, id);
        var branch = card["enclosing_if_branch"]!;
        var condition = branch["condition"]!;
        Assert.Equal("then", (string?)branch["branch"]);
        Assert.Equal("!app.Environment.IsDevelopment()", (string?)condition["excerpt"]);
        Assert.Equal(2, (int?)condition["location"]!["start_line"]);
        Assert.Equal(text.IndexOf('!'), (int?)condition["location"]!["start_byte_offset"]);
        Assert.Equal(5, (int?)branch["operation"]!["start_line"]);
        Assert.Equal("Program.cs", (string?)branch["operation"]!["path"]);
        Assert.DoesNotContain("IsDevelopment", (string)card["source_context"]!["excerpt"]!);
        Assert.StartsWith("fact-artifact-", (string?)condition["evidence_id"]);
    }

    [Fact]
    public void PathReviewRetainsLongConditionLocationWithoutPackingItsText()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        string condition = "Enabled" + new string('X', 256);
        source.Write("Catalog.cs", $$"""
            using System.Data.SqlClient;
            using Microsoft.AspNetCore.Mvc;
            class Catalog : ControllerBase {
                [HttpGet] public object Read([FromQuery] string query)
                {
                    if ({{condition}})
                        return new SqlCommand(query);
                    return null;
                }
            }
            """);
        string output = Path.Combine(artifacts.Root, "run");
        ReviewBundles.BuildRun(source.Root, output, 0, false, 128_000, 5, null, default, null);
        string request = Assert.Single(Directory.GetFiles(Path.Combine(output, "requests"), "*.json"));
        var review = Assert.Single(ReviewBundles.View(request, null)["reviews"]!.AsArray())!;
        var cue = review["enclosing_if_branch"]!;
        Assert.Equal("then", (string?)cue["branch"]);
        Assert.Equal("", (string?)cue["condition"]!["excerpt"]);
        Assert.Equal(6, (int?)cue["condition"]!["location"]!["start_line"]);
        Assert.Equal(7, (int?)cue["operation"]!["start_line"]);
        Assert.Equal((string?)review["anchor"]!["id"], (string?)review["selected_anchor_id"]);
    }

    [Fact]
    public void SelectedBundleRejectsSourceDriftBeforeWritingARequest()
    {
        using var source = new TestRepository();
        using var artifacts = new TestRepository();
        source.Write("preview.ts", "export function preview(text: string) { document.body.innerHTML = text; }");
        string inventory = Path.Combine(artifacts.Root, "inventory");
        string output = Path.Combine(artifacts.Root, "run");
        var receipt = ReviewBundles.CreateInventory(source.Root, inventory, false, null, null, null, out _);
        var stored = JsonNode.Parse(File.ReadAllText((string)receipt["inventory"]!))!;
        string id = (string)Assert.Single(stored["entries"]!.AsArray())!["review_id"]!;

        source.Write("preview.ts", "export function preview(text: string) { document.body.textContent = text; }");
        BundleOptions options = new(Inventory: inventory, ReviewIds: [id]);
        var error = Assert.Throws<InvalidDataException>(() =>
            ReviewBundles.BuildRun(source.Root, output, 6, false, 128_000, 5, null, options, null));
        Assert.Contains("source", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(output, "requests")));
    }

    [Fact]
    public void ConcurrentQueryJournalWritesRemainCompleteJsonLines()
    {
        using var repo = new TestRepository();
        string path = Path.Combine(repo.Root, "journal.jsonl");
        Parallel.For(0, 16, number =>
        {
            var journal = new QueryJournal(path, "source", ".", new() { ["sequence"] = number.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            if (number % 2 == 0) journal.Append(JsonSerializer.SerializeToElement(number), null);
            else journal.Append(null, "sample error");
        });

        var records = File.ReadLines(path).Select(line => JsonNode.Parse(line)!).ToArray();
        Assert.Equal(16, records.Length);
        Assert.Equal(16, records.Select(row => (string?)row["arguments"]?["sequence"]).Distinct().Count());
        Assert.Equal(8, records.Count(row => (string?)row["status"] == "ok" && row["output"] != null && row["error"] == null));
        Assert.Equal(8, records.Count(row => (string?)row["status"] == "error" && row["output"] == null && (string?)row["error"] == "sample error"));
    }
}
