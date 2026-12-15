using System.Text.Json.Nodes;

namespace Appsectarium;

internal static partial class ReviewBundles
{
    private sealed partial class LocalReviewState
    {
        private static JsonObject ContinueValue(JsonObject command, StreamState stream)
        {
            var attempt = stream.Current;
            var active = attempt.Plans.LastOrDefault();
            var plan = active?["plan"];
            Require(Str(command["continue_with"]) == "comprehensive" && Str(plan?["policy"]) == "value" &&
                plan?["runtime"] == null && attempt.FastReviewIds == null,
                "An inline Comprehensive handoff requires an active manual Value plan");
            var completion = CompletionView(attempt, ReviewSubjects(stream));
            var handoff = new JsonObject { ["value_status"] = Copy(completion["status"]), ["value_plan_id"] = Copy(active!["plan_id"]) };
            if (!Flag(completion["review_work_complete"]))
            {
                handoff["next_action"] = "continue_value";
                return handoff;
            }
            var next = Plan(new JsonObject { ["key"] = Copy(command["key"]), ["generation"] = attempt.Generation,
                ["expected_plan_id"] = Copy(active["plan_id"]), ["plan"] = ComprehensiveExtension(attempt, plan!) }, stream);
            handoff["next_action"] = "continue_comprehensive";
            handoff["comprehensive_plan_id"] = Copy(next["plan_id"]);
            return handoff;
        }

        private static JsonObject Plan(JsonObject cmd, StreamState stream)
        {
            Require(Reserved(stream).Count == 0, "Release active assignments before replacing the plan");
            if (cmd["work_package"] != null) ValidatePackage(stream, cmd);
            var attempt = stream.Current;
            Require(attempt.FastReviewIds == null || attempt.Plans.Count == 0, "Fast nominations are fixed by the receipt claim");
            var plan = Object(cmd, "plan");
            ValidatePlan(attempt.Binding, plan);
            string? parent = attempt.Plans.Count == 0 ? null : Str(attempt.Plans[^1]!["plan_id"]);
            Require(parent == Str(cmd["expected_plan_id"]), "Completion plan changed. Supply the current parent plan ID.");
            if (parent != null)
                Require(JsonNode.DeepEquals(attempt.Plans[^1]!["plan"]!["scoped_review_ids"], plan["scoped_review_ids"]),
                    "Plan updates must preserve the pinned review scope");
            else if (plan["scoped_review_ids"] != null)
            {
                var scope = Words(plan, "scoped_review_ids").ToHashSet(StringComparer.Ordinal);
                Require(attempt.Admissions.All(id => scope.Contains(Str(stream.Decisions[id]?["response"]?["review_id"])!)),
                    "Pinned scope cannot omit work already recorded in this attempt");
                attempt.ScopedReviews = scope;
            }
            if (parent != null && attempt.Plans[^1]!["plan"]!["modeling"] is {} previousModeling)
                Require(plan["modeling"] != null && (Str(previousModeling["status"]) != "required" || Str(plan["modeling"]?["status"]) == "required"),
                    "Plan updates must preserve the Full modeling choice or strengthen it to required");
            string id = IdentityHash("mehscanCompletionPlan/v1", new JsonArray(Copy(cmd["key"]), Copy(cmd["generation"]), (JsonNode?)parent, Copy(plan)));
            var saved = new JsonObject { ["plan_id"] = id, ["parent_plan_id"] = parent, ["generation"] = attempt.Generation, ["plan"] = Copy(plan) };
            if (cmd["work_package"] is {} package)
            {
                saved["work_package_id"] = Copy(package["package_id"]);
                if (package["payload"]!["knowledge"]?["sharing"] is {} sharing) stream.Sharing = Copy(sharing);
            }
            attempt.Plans.Add((JsonNode)saved);
            return new() { ["status"] = "planned", ["generation"] = attempt.Generation, ["plan_id"] = id };
        }

        private static JsonObject CompletionView(Attempt attempt, SortedDictionary<string,JsonObject> subjects)
        {
            var saved = attempt.Plans[^1]!;
            var plan = saved["plan"]!;
            var binding = attempt.Binding;
            bool fast = attempt.FastReviewIds != null;
            var selected = attempt.SelectedReviews.ToArray();
            var deferred = fast ? new JsonObject() : Copy(plan["deferred_review_ids"])!;
            var excluded = fast ? new JsonObject() : Copy(plan["excluded_review_ids"]) ?? new JsonObject();
            var coverageLimits = fast ? new JsonArray() : Copy(plan["native_coverage_limits"])!;
            List<string> missing = [], pending = [], issues = [], unassessed = [], limited = [];
            var changes = new JsonArray();
            var pendingChanges = new JsonArray();
            foreach (string id in selected)
            {
                var state = subjects[Subject(binding["subjects"]![id]!, binding["assessment_context"], binding["deployment"])];
                if (Str(state["state"]) != "recorded") missing.Add(id);
                else if (Str(state["decision"]) == "needs_review") pending.Add(id);
                else if (Str(state["decision"]) == "issue") issues.Add(id);
            }
            foreach (var change in Objects(fast ? null : plan["change_pass"]))
            {
                string path = Str(change["path"])!;
                switch (Str(change["status"]))
                {
                    case "unassessed": unassessed.Add(path); break;
                    case "coverage_gap": case "deferred": limited.Add(path); break;
                    case "needs_review": pendingChanges.Add((JsonNode)Pick(change, "path", "questions", "native_review_ids")); break;
                }
                var entry = Pick(change, "path", "status", "summary", "questions", "native_review_ids");
                entry["evidence"] = MapObjects(Objects(change["evidence"]).Select(e => Pick(e, "artifact_id", "source", "revision")));
                changes.Add((JsonNode)entry);
            }
            bool complete = missing.Count + unassessed.Count + limited.Count == 0;
            bool limits = limited.Count > 0 || coverageLimits.AsArray().Count > 0 || deferred.AsObject().Count > 0;
            var completion = new JsonObject { ["plan_id"] = Copy(saved["plan_id"]), ["policy"] = Copy(plan["policy"]), ["status"] = !complete ? "incomplete" : limits ? "complete_with_limits" : "complete",
                ["accounting_complete"] = unassessed.Count == 0, ["review_work_complete"] = complete, ["selected_review_count"] = selected.Length,
                ["deferred_review_ids"] = deferred, ["excluded_review_ids"] = excluded,
                ["missing_or_conflicting_review_ids"] = JsonStrings(missing), ["pending_review_ids"] = JsonStrings(pending), ["issue_review_ids"] = JsonStrings(issues),
                ["unassessed_changed_paths"] = JsonStrings(unassessed), ["limited_changed_paths"] = JsonStrings(limited), ["pending_changed_effects"] = pendingChanges,
                ["changed_paths"] = changes, ["native_coverage_limits"] = coverageLimits, ["security_resolution"] = "not_established" };
            if (plan["modeling"] != null) completion["modeling"] = Copy(plan["modeling"]);
            if (fast) completion["audit_mode"] = "fast";
            if (plan["scoped_review_ids"] is {} scope)
            {
                completion["scoped_review_ids"] = Copy(scope);
                completion["outside_scope_review_ids"] = JsonStrings(Object(binding, "subjects").Select(p => p.Key)
                    .Where(id => !attempt.ScopedReviews!.Contains(id)).Order(ChangedSnapshot.PathOrder));
            }
            return completion;
        }
    }
}
