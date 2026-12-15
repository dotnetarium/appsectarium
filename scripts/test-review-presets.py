"""Replay scripted source answers against the installed skill and native queue."""

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory


PRESETS = {"Fast": "value", "Standard": "comprehensive", "Full": "comprehensive"}
FIXTURE_GROUPS = ("shared", "Ordinary", "Deployment", "Extra", "Stable", "Backlog")
SHARED_CHECK = "Read the registered renderer and verify both callers reach it."
DEPLOYMENT_CHECK = "Which route policy is deployed for this endpoint?"
DEPLOYMENT_BLOCKER = "The staging route policy is unavailable."
CHECKS = {
    "shared": SHARED_CHECK,
    "Ordinary": "Check whether the role requirement gates the preference write.",
    "Deployment": DEPLOYMENT_CHECK,
    "Extra": "Read the remaining helper.",
    "Stable": "Read the retained helper.",
    "Backlog": "Read the untouched helper.",
    "Labels.cs": "Check whether the changed display label governs a protected effect.",
}


def source(directory):
    directory.mkdir()
    files = {
        "Entry.cs": """using Microsoft.AspNetCore.Mvc;
public class RouteController(Left l, Right r) : ControllerBase {
    [HttpGet] public void Run([FromQuery] string label) { l.Pass(label); r.Pass(label); }
}
""",
        "Report.cs": """using Microsoft.Extensions.Logging;
public class Report(ILogger<Report> logger) { public void Show(string message) => logger.LogWarning(message); }
""",
        "Renderer.cs": """class FixtureRenderer {
    public void Render(System.IO.TextWriter writer, string message) => writer.WriteLine(message);
}
""",
    }
    for name in ("Left", "Right"):
        files[name + ".cs"] = f"public class {name}(Report report) {{ public void Pass(string text) => report.Show(text); }}\n"
    files["OrdinaryController.cs"] = """public class OrdinaryController : Microsoft.AspNetCore.Mvc.ControllerBase {
    [HttpPost]
    public void UpdateOrdinary(int id) { if (User.IsInRole("FixtureEditor")) Save(id); }
    private static void Save(int id) { selectedPreference = id; }
    private static int selectedPreference;
    public int CurrentPreference() => selectedPreference;
}
"""
    files["DeploymentController.cs"] = """public class DeploymentController : Microsoft.AspNetCore.Mvc.ControllerBase {
    [HttpPost]
    public void UpdateDeployment(int id) { Save(id); }
    private static void Save(int id) { selectedPreference = id; }
    private static int selectedPreference;
    public int CurrentPreference() => selectedPreference;
    // The staging route policy is provided outside this fixture.
}
"""
    for name in ("Extra", "Stable", "Backlog"):
        files[name + "Controller.cs"] = (
            f"class {name}Controller {{\n    [HttpPost]\n    public void Update{name}(int id) {{ Save(id); }}\n"
            "    private static void Save(int id) { }\n}\n"
        )
    for path, content in files.items():
        (directory / path).write_text(content, encoding="utf-8")


class Replay:
    def __init__(self, scanner, directory, preset):
        self.scanner = scanner
        self.directory = directory
        directory.mkdir()
        self.env = dict(os.environ, APPSECTARIUM_STATE_HOME=str(directory / "state"))
        self.config = self.save("config", {"repository_key": "fixture:preset-replay", "stream": preset,
                                           "deployment": "staging"})
        self.batches = []

    def run(self, *args):
        return json.loads(subprocess.check_output([self.scanner, *args], env=self.env))

    def reject(self, message, *args):
        run = subprocess.run([self.scanner, *args], env=self.env, capture_output=True, text=True, check=False)
        assert run.returncode == 2 and message in run.stderr, run.stderr

    def save(self, name, data):
        path = self.directory / (name + ".json")
        path.write_text(json.dumps(data), encoding="utf-8")
        return path

    def prepare(self, checkout, name):
        self.checkout = checkout
        self.inventory = self.directory / name
        prepared = self.run("project", "prepare", checkout, "--config", self.config, "--output", self.inventory,
                            "--all-marker-pages", "true")
        assert prepared["memory"]["status"] == "captured", prepared["memory"]
        self.project = self.inventory / "project-run.json"

    def prepare_fixture(self, checkout, name):
        self.prepare(checkout, name)
        self.groups = {key: [] for key in FIXTURE_GROUPS}
        for entry in json.loads((self.inventory / "inventory.json").read_bytes())["entries"]:
            path = entry["path"]
            self.groups["shared" if path == "Report.cs" else path.removesuffix("Controller.cs")].append(entry["review_id"])
        assert len(self.groups["shared"]) == 2 and all(len(self.groups[n]) == 1 for n in self.groups if n != "shared")

    def ids(self, names):
        return sorted(review for name in names for review in self.groups[name])

    def claim(self, name, generation):
        self.claim_file = self.save(name + "-claim", self.run("state", "claim", "--project-run", self.project,
                                    "--expected-generation", str(generation), "--attempt-id", name, "--operation-key", name))

    def owned(self, command, *args):
        return self.run("state", command, "--project-run", self.project, "--claim", self.claim_file, *args)

    def plan(self, name, names, scope, policy="value", parent=None, *, modeling=None):
        flags = [] if scope is None else ["--scope-review-ids", scope]
        if names is None:
            flags += ["--selection", "policy"]
        draft = self.run("state", "plan-template", "--project-run", self.project, "--policy", policy, *flags)
        if policy == "full":
            legacy = self.run("state", "plan-template", "--project-run", self.project, "--policy", "comprehensive", *flags)
            assert "modeling" not in legacy
            legacy["modeling"] = {"status": "required"}
            assert draft == legacy
        if modeling is not None:
            draft["modeling"] = modeling
        if names is not None:
            selected = self.ids(names)
            if policy == "value":
                draft["deferred_review_ids"] = {review: "Resume with the next source check."
                                                for review in draft["selected_review_ids"] if review not in selected}
                draft["selected_review_ids"] = selected
            assert draft["selected_review_ids"] == selected
        parents = [] if parent is None else ["--expected-plan-id", parent]
        return self.owned("plan", "--input", self.save(name, draft), "--operation-key", name, *parents)["result"]["plan_id"]

    def batch(self, name, names, *, pending=False, named_case=None):
        by_id = {review: group for group in names for review in self.groups[group]}
        ids = sorted(by_id)
        arguments = ("--review-ids", ",".join(ids))
        work = self.owned("work", *arguments)
        assert work["payload"]["review_ids"] == ids
        bundles = self.directory / name
        self.run("investigate", "review-bundles", self.checkout, "--inventory", self.inventory, "--output", bundles, *arguments)
        if named_case is not None:
            manifest = bundles / "manifest.json"
            contents = json.loads(manifest.read_bytes())
            contents["source_review_cases"] = [named_case]
            manifest.write_text(json.dumps(contents), encoding="utf-8")
        answered = {}
        for request in (bundles / "requests").glob("*.json"):
            responses = []
            for review in json.loads(request.read_bytes())["review_ids"]:
                group = by_id[review]
                answered[review] = CHECKS[group]
                unresolved = pending or group == "Deployment"
                evidence = [{"path": "Report.cs" if group == "shared" else group + "Controller.cs",
                             "start_line": 2 if group == "shared" else 3, "end_line": 2 if group == "shared" else 4}]
                if group == "shared" and not pending:
                    evidence.extend([{"path": "Entry.cs", "start_line": 3, "end_line": 3},
                                     {"path": "Renderer.cs", "start_line": 2, "end_line": 2}])
                responses.append({"review_id": review, "decision": "needs_review" if unresolved else "not_issue",
                                  "confidence": "medium", "summary": CHECKS[group], "reason": "Scripted source answer.",
                                  "checks": [CHECKS[group]] if unresolved else [],
                                  "blockers": [DEPLOYMENT_BLOCKER] if group == "Deployment" else [],
                                  "evidence": evidence})
            subprocess.run([self.scanner, "investigate", "review-bundle-finalize", "--bundle", request,
                            "--draft", self.save(name + "-" + request.stem, {"results": responses}), "--source-root", self.checkout,
                            "--journal-dir", self.directory / (name + "-citations"), "--output", bundles / "responses" / request.name],
                           check=True, env=self.env, stdout=subprocess.DEVNULL)
        report = self.run("report", "--run", bundles, "--source-root", self.checkout)
        parents = work["payload"]["expected_parents"]
        links = [{"decision_id": r["decision_id"], "parents": parents[r["response"]["review_id"]], "reason": "Reviewed the deciding evidence."}
                 for r in report.get("decision_records", [])
                 if parents[r["response"]["review_id"]] not in ([], [r["decision_id"]])]
        extra = ["--supersessions", self.save(name + "-links", links)] if links else []
        result = self.owned("record", "--work-package", self.save(name + "-work", work), "--run", bundles,
                            "--operation-key", name, *extra)
        self.batches.append(answered)
        return result, self.status()

    def status(self):
        return self.run("state", "status", "--project-run", self.project)["completion"]

    def close(self, name, result):
        return self.save(name, self.run("state", "end", "--project-run", result["project_run"], "--claim", self.claim_file,
                                       "--status", "auto", "--operation-key", name))


def replay(scanner, root, base, head, preset, delta):
    fixture = Replay(scanner, root, preset)
    scope = None
    all_groups = list(FIXTURE_GROUPS)
    if delta:
        fixture.prepare_fixture(base, "base")
        fixture.claim("baseline", 0)
        fixture.plan("baseline-plan", ["Stable"], scope)
        admission, _ = fixture.batch("baseline-stable", ["Stable"])
        close = fixture.close("baseline-close", admission)
        baseline = fixture.save("baseline", fixture.run("memory", "review-delta", "--close-receipt", close))
        fixture.batches.clear()
        fixture.prepare_fixture(head, "head")
        comparison = fixture.run("memory", "review-delta", "--project-run", fixture.project, "--baseline", baseline)
        all_groups = ["shared", "Ordinary", "Deployment", "Extra"]
        assert comparison["affected_review_ids"] == fixture.ids(all_groups), comparison["affected_review_ids"]
        assert comparison["changed_paths"]["added"] == ["Labels.cs"]
        assert next(r for r in comparison["reviews"] if r["review_id"] in fixture.groups["Stable"])["next_action"] == "retain"
        assert next(r for r in comparison["reviews"] if r["review_id"] in fixture.groups["Backlog"])["reasons"] == ["baseline_unassessed"]
        scope = fixture.save("scope", comparison["affected_review_ids"])
    else:
        fixture.prepare_fixture(base, "base")

    expected = [group for group in all_groups if preset != "Fast" or group != "shared"]
    first_group = "Ordinary" if preset == "Fast" else "shared"
    first_ids = fixture.ids([first_group])
    other = [group for group in expected if group != first_group]
    named_case = None
    if delta:
        excerpt = fixture.run("investigate", "source", head, "--path", "Labels.cs", "--start-line", "1", "--end-line", "1")
        assert excerpt["results"]["text"].strip() == 'class Labels { public const string Title = "Summary"; }'
        named_case = {"id": "labels", "owner_path": "Labels.cs", "actor": "Source maintainer",
                      "conditions": "This change supplies a display label.", "status": "reviewed", "next_deciding_facts": [],
                      "checks": [{"id": "label-effect", "question": CHECKS["Labels.cs"], "status": "satisfied",
                                  "summary": "The checked file only declares a display label.",
                                  "evidence": [{"path": "Labels.cs", "start_line": 1, "end_line": 1}]}]}
    fixture.claim("review", int(delta))
    plan = fixture.plan("priority-plan", None, scope, policy=PRESETS[preset])
    status_args = ("state", "status", "--project-run", fixture.project)
    planned = fixture.run(*status_args)
    _, status = fixture.batch("priority", [first_group], pending=True)
    shared = fixture.groups["shared"]
    assert status["pending_review_ids"] == first_ids
    checkpoint_status = fixture.run(*status_args)
    assert checkpoint_status["attempt_status"] == "running"
    assert checkpoint_status["attempt_id"] == planned["attempt_id"] and status["plan_id"] == plan
    assert checkpoint_status["sequence"] > planned["sequence"]
    assert planned["completion"]["missing_or_conflicting_review_ids"] == fixture.ids(expected)
    assert checkpoint_status["completion"] == status
    assert status["missing_or_conflicting_review_ids"] == fixture.ids(other)
    assert not status["review_work_complete"]
    grouped = fixture.run("investigate", "review-inventory-list", "--inventory", fixture.inventory,
                          "--selection", "full", "--group-by", "handoff")
    assert any(set(group["review_ids"]) == set(shared) for group in grouped["groups"])
    # Simulate interruption between batches. A fresh CLI process reads the saved claim and work.
    checkpoint = fixture.save("resume", {"plan_id": plan, "verify_ids": first_ids, "deciding_fact": CHECKS[first_group]})
    resumed_queue = json.loads(checkpoint.read_bytes())
    resumed = fixture.owned("work", "--review-ids", ",".join(resumed_queue["verify_ids"]))["payload"]
    assert resumed["plan_id"] == resumed_queue["plan_id"]
    assert all(resumed["expected_parents"][review] for review in first_ids)
    result, status = fixture.batch("verify-priority", [first_group])
    assert status["pending_review_ids"] == []
    if preset == "Standard":
        for group in ("Ordinary", "Deployment"):
            path = group + "Controller.cs"
            excerpt = fixture.run("investigate", "source", head, "--path", path,
                                  "--start-line", "2", "--end-line", "4")["results"]["text"]
            assert f"Update{group}" in excerpt and "selectedPreference = id" in excerpt
        stub = fixture.run("investigate", "source", head, "--path", "ExtraController.cs",
                           "--start-line", "2", "--end-line", "4")["results"]["text"]
        assert "UpdateExtra" in stub and "Save(int id) { }" in stub
        assert fixture.owned("work", "--review-ids", fixture.ids(["Extra"])[0])["payload"]["plan_id"] == plan
    elif preset == "Full":
        fixture.plan("broader-plan", None, scope, policy="full", parent=plan,
                     modeling={"status": "not_applicable", "reason": "The fixture's explicit checks cover its source effects."})
        fixture.reject("Account for remaining Full review work", "state", "end", "--project-run", result["project_run"],
                       "--claim", fixture.claim_file, "--status", "auto", "--operation-key", "review-close")
    if other:
        result, status = fixture.batch("remaining", other, named_case=named_case)
    assert status["missing_or_conflicting_review_ids"] == []
    pending = fixture.ids(["Deployment"]) if "Deployment" in expected else []
    assert status["pending_review_ids"] == pending
    unassessed = fixture.ids([group for group in all_groups if group not in expected])
    assert sorted(status["deferred_review_ids"]) == unassessed
    outside = status.get("outside_scope_review_ids", [])
    assert outside == (fixture.ids(["Stable", "Backlog"]) if delta else [])
    first, verification = fixture.batches[:2]
    assert first == verification == {review: CHECKS[first_group] for review in first_ids}
    checked = {review: question for batch in fixture.batches for review, question in batch.items()}
    assert checked == {review: CHECKS[group] for group in expected for review in fixture.groups[group]}
    close = fixture.close("review-close", result)
    report = fixture.run("report", "--close-receipt", close)
    closed = fixture.run(*status_args)
    assert closed["attempt_status"] == json.loads(close.read_bytes())["result"]["status"]
    assert closed["attempt_id"] == planned["attempt_id"] and closed["sequence"] > checkpoint_status["sequence"]
    if pending:
        response, = (row["response"] for row in report["decision_records"] if row["response"]["review_id"] in pending)
        assert response["checks"] == [DEPLOYMENT_CHECK] and response["investigation"]["blockers"] == [DEPLOYMENT_BLOCKER]
    if delta:
        assert report["source_review_cases"] == [named_case]
        if preset == "Full":
            ids = fixture.ids(["Deployment"])
            verify = fixture.run("state", "claim", "--close-receipt", close, "--verify-review-ids", ",".join(ids),
                                 "--attempt-id", "verify-delta", "--operation-key", "verify-delta")
            verify_claim = fixture.save("verify-delta-claim", verify)
            work = fixture.run("state", "work", "--project-run", fixture.project, "--claim", verify_claim,
                               "--review-ids", ",".join(ids))["payload"]
            assert work["review_ids"] == ids and work["scoped_review_ids"] == comparison["affected_review_ids"]
            assert fixture.status()["outside_scope_review_ids"] == outside and "modeling" not in fixture.status()
            assert fixture.run("report", "--close-receipt", close) == report
    stop = "missing_prerequisite" if pending else "effort_complete"
    outcome = {"scope": "delta" if delta else "repository", "preset": preset, "checked": checked, "verified": first_ids,
               "pending": pending, "unassessed": unassessed, "outside_scope": outside, "stop": stop,
               "named_checks": report.get("source_review_cases", [])}
    fixture.save("outcome", outcome)
    return outcome


def walkthrough(scanner, root, *, closed_standard):
    root.mkdir()
    checkout = root / "source"
    checkout.mkdir()
    path = "SummaryGate.cs"
    branch = "return canView ? total : 0;"
    (checkout / path).write_text(
        f"public static class SummaryGate {{\n    public static int DisplayTotal(bool canView, int total) {{\n        {branch}\n    }}\n}}\n",
        encoding="utf-8")
    question = "Does the local gate suppress the total when viewing is disabled?"
    runtime_question = "Which policy supplies the viewing flag in staging?"
    missing = "The staging policy binding for the viewing flag."
    citation = {"path": path, "start_line": 3, "end_line": 3}
    quote = dict(citation, quote=branch)
    fixture = Replay(scanner, root / "review", "Standard")
    fixture.prepare(checkout, "initial")
    assert json.loads((fixture.inventory / "inventory.json").read_bytes())["entries"] == []
    fixture.claim("standard-start", 0)
    fixture.plan("walkthrough-plan", [], None, policy="comprehensive")

    plan = fixture.run("investigate", "source-review-plan", checkout, "--inventory", fixture.inventory)
    assignment, = plan["assignments"]
    assert assignment["review_ids"] == []
    proposal = {"key": "summary-gate", "assignment_id": assignment["id"], "capability": "authorization",
                "cwes": ["CWE-862"], "question": question, "mechanism": "A local condition controls the display total.",
                "consequence": "The summary reflects the viewing flag.", "priority": "value",
                "anchor": quote, "evidence": [quote]}
    validated = fixture.run("investigate", "source-review-check", checkout, "--inventory", fixture.inventory,
                            "--source-plan", fixture.save("source-plan", plan), "--input",
                            fixture.save("source-proposal", {"inspected": [], "proposals": [proposal]}))
    assert validated["source_validated_questions"] == 1

    queue = {"summary-gate": {"state": "ready", "next_deciding_fact": question, "evidence": citation},
             "staging-binding": {"state": "blocked", "next_deciding_fact": missing}}
    saved_queue = fixture.save("walkthrough-queue", queue)
    resumed = fixture.owned("work", "--review-ids", "")["payload"]
    assert resumed["generation"] == 1 and resumed["review_ids"] == []
    assert json.loads(saved_queue.read_bytes())["summary-gate"]["state"] == "ready"
    case = {"id": "summary-flow", "owner_path": path, "actor": "Summary viewer",
            "conditions": "The application supplies a viewing flag.", "status": "reviewed",
            "next_deciding_facts": [question, missing],
            "checks": [{"id": "summary-gate", "question": question, "status": "not_checked"},
                       {"id": "staging-binding", "question": runtime_question, "status": "unresolved",
                        "next_deciding_fact": missing}]}
    batch, _ = fixture.batch("named-checkpoint", [], named_case=case)
    standard_attempt = "standard-start"
    original = None
    if closed_standard:
        original = fixture.close("standard-checkpoint", batch)
        saved_report = fixture.run("report", "--close-receipt", original)
        assert not saved_report.get("decision_records") and saved_report["source_review_cases"] == [case]
        standard_attempt = "standard-resume"
        fixture.claim_file = fixture.save("standard-resume-claim", fixture.run("state", "claim", "--close-receipt", original,
                                         "--attempt-id", standard_attempt, "--operation-key", standard_attempt))
        assert fixture.owned("work", "--review-ids", "")["payload"]["generation"] == 2
    excerpt = fixture.run("investigate", "source", checkout, "--path", path, "--start-line", "3", "--end-line", "3")
    assert excerpt["results"]["text"].strip() == branch
    answer = "The false branch returns zero."
    case["checks"][0].update(status="satisfied", summary=answer, evidence=[citation])
    case["next_deciding_facts"] = [missing]
    queue["summary-gate"].update(state="resolved", answer=answer)
    fixture.save("walkthrough-queue", queue)
    fact = fixture.run("memory", "knowledge-put", "--source-root", checkout, "--inventory", fixture.inventory, "--input",
                       fixture.save("source-fact", {"key": "summary-gate", "author": "fixture", "origin": "source_observation",
                                    "statement": answer, "scope": {"path": path}, "source_paths": [path], "evidence": [path + ":3"]}))
    batch, _ = fixture.batch("named-resume", [], named_case=case)
    full_attempt = standard_attempt
    if closed_standard:
        standard_close = fixture.close("standard-close", batch)
        full_attempt = "full-resume"
        fixture.claim_file = fixture.save("full-claim", fixture.run("state", "claim", "--close-receipt", standard_close,
                                         "--attempt-id", full_attempt, "--operation-key", full_attempt))
    work = fixture.owned("work", "--review-ids", "")["payload"]
    assert work["generation"] == (3 if closed_standard else 1) and work["review_ids"] == []
    plan = fixture.plan("modeled-full-plan", [], None, policy="full", parent=work["plan_id"])
    owned = ("--project-run", fixture.project, "--claim", fixture.claim_file)
    fixture.reject("Save the planned model checkpoint", "state", "work", *owned, "--review-ids", "")
    fixture.reject("Save the final model checkpoint", "state", "end", *owned,
                   "--status", "auto", "--operation-key", "full-close")
    assert fixture.status()["modeling"] == {"status": "required"}
    assert not fixture.status()["overall_review_work_complete"]
    snapshot = fixture.run("memory", "snapshot", "--source-root", checkout, "--inventory", fixture.inventory)
    model = {"schema_version": 1, "repository_key": "fixture:preset-replay", "source_revision": snapshot["source_fingerprint"],
             "model_id": "summary-policy", "revision": "planned", "parent_revision": None,
             "origin": {"kind": "comprehensive_follow_up", "author": "fixture", "run_id": full_attempt,
                        "parent_attempt_id": standard_attempt, "plan_id": plan, "checkpoint_id": "planned"},
             "scope": {"description": "Summary display", "deployment": None, "coverage_limits": [], "state": "planned", "stop_reason": None},
             "flows": [{"id": "summary-flow", "actor": "Summary viewer", "authority": "Viewing flag", "entry_point": path,
                        "data": ["Total"], "trust_boundary": "Policy to presentation", "protected_effect": "Display the total",
                        "expected_control": "Suppress the total when viewing is disabled.", "assumptions": [],
                        "members": [{"site_id": path, "evidence_ids": ["branch"], "exception": None}],
                        "disposition": "investigate", "reason": "Verify the display control and its binding.", "evidence_ids": ["branch"],
                        "check_ids": ["summary-gate", "staging-binding"], "reopen_when": "The condition or its binding changes."}],
             "checks": [{"id": check_id, "revision": "first", "parent_revision": None, "kind": "owner_requirement", "question": text,
                         "deployment": target, "status": "unstarted", "answer": None, "missing_fact": None,
                         "evidence_ids": ["branch"], "review_ids": []}
                        for check_id, text, target in [("summary-gate", question, None), ("staging-binding", runtime_question, "staging")]],
             "evidence": [{"id": "branch", "statement": "Local branch selects the display total.", "artifact": "source", "path": path,
                           "first_line": 3, "last_line": 3, "sha256": hashlib.sha256((checkout / path).read_bytes()).hexdigest(), "deployment": None}]}
    fixture.owned("model-checkpoint", "--input", fixture.save("planned-model", model), "--operation-key", "planned-model")
    status = fixture.run("state", "status", "--project-run", fixture.project)
    assert status["threat_model"]["pending_check_ids"] == ["summary-gate", "staging-binding"]
    assert fixture.owned("work", "--review-ids", "")["payload"]["plan_id"] == plan
    assert fixture.run("memory", "model-work", "--project-run", fixture.project, "--model", "summary-policy")["checks"]
    fixture.reject("Save the final model checkpoint", "state", "end", *owned,
                   "--status", "finished", "--operation-key", "full-close")
    model.update(revision="finished", parent_revision="planned")
    model["origin"]["checkpoint_id"] = "finished"
    model["scope"].update(state="finished", stop_reason=missing)
    model["checks"][0].update(revision="second", parent_revision="first", status="satisfied", answer=answer)
    model["checks"][1].update(revision="second", parent_revision="first", status="deferred", missing_fact=missing)
    fixture.owned("model-checkpoint", "--input", fixture.save("finished-model", model), "--operation-key", "finished-model")
    batch, _ = fixture.batch("modeled-walkthrough", [])
    full_close = fixture.close("full-close", batch)
    completion = fixture.status()
    assert completion["review_work_complete"] and not completion["verification_complete"]
    full_report = fixture.run("report", "--close-receipt", full_close)
    assert full_report["modeled_review"]["summary"]["satisfied"] == 1
    assert full_report["modeled_review"]["summary"]["deferred"] == 1
    if original is not None:
        assert fixture.run("report", "--close-receipt", original) == saved_report

    def applicable_fact():
        items = fixture.run("memory", "knowledge-list", "--source-root", fixture.checkout, "--inventory", fixture.inventory,
                            "--item", fact["revision"]["item_id"])["items"]
        item, = items
        assert item["revision"]["revision_id"] == fact["revision"]["revision_id"]
        return item["applicable_to_current_source"]

    assert applicable_fact()
    changed = root / "changed"
    shutil.copytree(checkout, changed)
    (changed / path).write_text((changed / path).read_text(encoding="utf-8").replace(" : 0;", " : -1;"), encoding="utf-8")
    fixture.prepare(changed, "changed")
    assert not applicable_fact()


def marker_continuity(scanner, root):
    checkout = root / "marker-source"
    checkout.mkdir()
    for name, count in (("Updates", 10), ("Unchanged", 1)):
        methods = "\n".join(f"    [HttpPost] public void Update{index}(int id) {{ Save(id); }}"
                            for index in range(count))
        (checkout / f"{name}Controller.cs").write_text(
            f"class {name}Controller {{\n{methods}\n    private static void Save(int id) {{ }}\n}}\n", encoding="utf-8")

    fixture = Replay(scanner, root / "markers", "markers")
    fixture.prepare(checkout, "inventory")

    def entries(directory):
        return {entry["review_id"]: entry for entry in json.loads((directory / "inventory.json").read_bytes())["entries"]}

    legacy, page = fixture.directory / "legacy", fixture.directory / "page"
    arguments = ("investigate", "review-inventory", checkout, "--repository-key", "fixture:preset-replay")
    fixture.run(*arguments, "--output", legacy)
    fixture.run(*arguments, "--continue-from", legacy, "--marker-page", "1", "--output", page)
    early, supplemental, combined = entries(legacy), entries(page), entries(fixture.inventory)
    assert len(early) == 9 and len(supplemental) == 2 and early.keys().isdisjoint(supplemental)
    assert combined.keys() == early.keys() | supplemental.keys()
    overview = json.loads((fixture.inventory / "overview.json").read_bytes())
    assert overview["marker_admission"] == {"page": 0, "recognized": 11, "previously_admitted": 0,
                                              "admitted": 11, "budget_deferred": 0, "all_pages": True}

    changed = fixture.directory / "changed.txt"
    changed.write_text("UpdatesController.cs\n", encoding="utf-8")
    impact = fixture.directory / "impact"
    fixture.run(*arguments, "--files-from", changed, "--all-marker-pages", "true", "--output", impact)
    assert entries(impact).keys() == {rid for rid, entry in combined.items() if entry["path"] == "UpdatesController.cs"}

    def record(name, ids):
        selection = ("--review-ids", ",".join(sorted(ids)))
        work = fixture.owned("work", *selection)
        bundles = fixture.directory / name
        manifest = fixture.run("investigate", "review-bundles", checkout, "--inventory", fixture.inventory,
                               "--output", bundles, *selection)
        assert manifest["review_count"] == len(ids)
        for request in (bundles / "requests").glob("*.json"):
            results = []
            for rid in json.loads(request.read_bytes())["review_ids"]:
                entry = combined[rid]
                results.append({"review_id": rid, "decision": "not_issue", "confidence": "medium",
                                "summary": "The fixture operation delegates to its empty helper.",
                                "reason": "The helper has no protected effect.",
                                "evidence": [{"path": entry["path"], "start_line": entry["line"],
                                              "end_line": entry["line"]}]})
            subprocess.run([scanner, "investigate", "review-bundle-finalize", "--bundle", request,
                            "--draft", fixture.save(request.stem, {"results": results}), "--source-root", checkout,
                            "--journal-dir", fixture.directory / "citations", "--output", bundles / "responses" / request.name],
                           check=True, env=fixture.env, stdout=subprocess.DEVNULL)
        return fixture.owned("record", "--work-package", fixture.save(name + "-work", work), "--run", bundles,
                             "--operation-key", name)

    priority_id = min(early)
    fixture.groups = {"priority": [priority_id], "broader": sorted(combined.keys() - {priority_id})}
    fixture.claim("marker-review", 0)
    priority = fixture.plan("marker-priority", ["priority"], None)
    record("marker-priority-batch", {priority_id})
    fixture.plan("marker-full", ["priority", "broader"], None, policy="comprehensive", parent=priority)
    admission = record("marker-broader-batch", combined.keys() - {priority_id})
    assert fixture.status()["review_work_complete"]
    close = fixture.close("marker-close", admission)
    assert json.loads(close.read_bytes())["memory"]["status"] == "retained"
    assert fixture.run("memory", "export", "--close-receipt", close)
    ledger = fixture.directory / "ledger.json"
    fixture.run("investigate", "review-ledger", "--inventory", fixture.inventory, "--history", fixture.directory,
                "--output", ledger)
    assert json.loads(ledger.read_bytes())["reviewed"].keys() == combined.keys()
    history = fixture.run("state", "history", "--project-run", fixture.project)
    assert len(history["attempts"]) == 1
    assert {record["response"]["review_id"] for record in history["decisions"].values()} == combined.keys()


def check(scanner, root):
    skill = scanner.parent / "skills" / "appsectarium"
    entry = (skill / "SKILL.md").read_text(encoding="utf-8")
    guide = skill / "references" / "package" / "docs" / "review-effort.md"
    assert "references/package/docs/review-effort.md" in entry
    rules = guide.read_text(encoding="utf-8")
    assert rules == (scanner.parent / "docs" / guide.name).read_text(encoding="utf-8")
    assert all(f"| **{preset}**" in rules for preset in PRESETS)
    static_scope = rules.split("## Static review scope\n", 1)[1].split("\n## ", 1)[0]
    assert "existing test source" in static_scope and "mark it pending" in static_scope
    for document in (skill / "SKILL.md", *(skill / "references" / ref for ref in (
        "host-review.md", "source-review.md", "runtime-review.md", "review-workflow.md",
    ))):
        contents = document.read_text(encoding="utf-8")
        link = re.search(r"\]\(([^)]+)#static-review-scope\)", contents)
        assert link and (document.parent / link[1]).resolve() == guide, document
    metadata = (skill / "agents" / "openai.yaml").read_text(encoding="utf-8")
    assert "static Standard review" in metadata and "pinned source and supplied evidence" in metadata
    host = (skill / "references" / "host-review.md").read_text(encoding="utf-8")
    assert "Fast covers the native Value selection" in entry and "Standard covers the native" in entry
    assert "For a Full review, finish the priority work" in host and "state plan-template --policy full" in host
    assert "--all-marker-pages true --memory-mode persistent" in host
    assert "## Handle interruptions\n" in rules
    assert f"references/package/docs/{guide.name}#handle-interruptions" in entry
    assert f"package/docs/{guide.name}#handle-interruptions" in host
    preparation = host.split("## Prepare a new review\n", 1)[1].split("## Plan checks from the source\n", 1)[0]
    assert (preparation.index("--policy value --selection policy")
            < preparation.index("--policy comprehensive --selection policy")
            < preparation.index("state plan --project-run")
            < preparation.index("state work --project-run"))
    broader = host.split("For a Full review, finish the priority work", 1)[1].split("## Record and verify a batch", 1)[0]
    assert broader.index("threat model checkpoint") < broader.index("request fresh work")
    base, head = root / "base", root / "head"
    source(base)
    shutil.copytree(base, head)
    for path in ("Report.cs", "OrdinaryController.cs", "DeploymentController.cs", "ExtraController.cs"):
        with (head / path).open("a", encoding="utf-8") as output:
            output.write("// Source changed in the fixture delta.\n")
    (head / "Labels.cs").write_text('class Labels { public const string Title = "Summary"; }\n', encoding="utf-8")
    for delta in (False, True):
        fast, standard, full = (replay(scanner, root / f"{preset}-{delta}", base, head, preset, delta) for preset in PRESETS)
        assert fast["checked"].keys() < standard["checked"].keys() == full["checked"].keys()
        assert standard["verified"] == full["verified"]
        assert fast["stop"] == standard["stop"] == full["stop"] == "missing_prerequisite"
        print(json.dumps([fast, standard, full], sort_keys=True))
    walkthrough(scanner, root / "walkthrough-open", closed_standard=False)
    walkthrough(scanner, root / "walkthrough-closed", closed_standard=True)
    marker_continuity(scanner, root)


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(sys.argv[1]).resolve(), Path(directory))
