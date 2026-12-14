"""Exercise grouped Value, Comprehensive, and Fast reviews through the packaged CLI."""

import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
from tempfile import TemporaryDirectory


def check(scanner, root):
    env = dict(os.environ, APPSECTARIUM_STATE_HOME=str(root / "state"))
    source = root / "src"
    source.mkdir()
    (source / "Entry.cs").write_text("""
using Microsoft.AspNetCore.Mvc;
public class RouteController(Left l, Right r) : ControllerBase {
    [HttpGet] public void Run([FromQuery] string label) { l.Pass(label); r.Pass(label); }
}""", encoding="utf-8")
    for name in ("Left", "Right"):
        (source / f"{name}.cs").write_text(
            f"public class {name}(Report report) {{ public void Pass(string text) => report.Show(text); }}",
            encoding="utf-8")
    (source / "Report.cs").write_text("""
using Microsoft.Extensions.Logging;
public class Report(ILogger<Report> logger) { public void Show(string message) => logger.LogWarning(message); }
""", encoding="utf-8")

    def capture(*args):
        return subprocess.check_output([scanner, *args], env=env)

    def run(*args):
        return json.loads(capture(*args))

    def save(name, value):
        path = root / (name + ".json")
        path.write_text(json.dumps(value), encoding="utf-8")
        return path

    inventory = root / "inventory"
    project = inventory / "project-run.json"
    config = save("config", {"repository_key": "fixture:handoffs", "stream": "main"})
    run("project", "prepare", source, "--config", config, "--output", inventory)

    pending_check = "Confirm the registered provider's handling of the message."
    deployment_blocker = "The deployment's registered logging provider is unavailable."

    def record(name, policy, project_run, claim, planned, selected, *options, retry=False,
               keep_conflict=False, blocker=None, resolved=False):
        reviewer = "continuity-fixture"
        work = run("state", "work", "--project-run", project_run, "--claim", claim,
                   "--review-ids", ",".join(selected))
        payload = work["payload"]
        assert payload["policy"] == policy and payload["planned_review_ids"] == planned, work
        assert payload["review_ids"] == selected, work
        output = root / name
        manifest = run("investigate", "review-bundles", source, "--output", output,
                       "--inventory", inventory, "--review-ids", ",".join(selected))
        assert manifest["review_count"] == len(selected)
        for request in (output / "requests").glob("*.json"):
            ids = json.loads(request.read_text(encoding="utf-8"))["review_ids"]
            summary = "The fixture leaves the logging provider unspecified."
            if keep_conflict:
                summary = "The logging provider binding is still unknown after the second inspection."
            rows = []
            for review_id in ids:
                row = {"review_id": review_id, "decision": "not_issue" if resolved else "needs_review",
                       "confidence": "medium", "summary": "The test resolved this review." if resolved else summary,
                       "reason": "The call uses an injected logging interface.",
                       "evidence": [{"path": "Report.cs", "start_line": 3, "end_line": 3}]}
                if not resolved:
                    row["checks"] = [pending_check]
                if blocker:
                    row["blockers"] = [blocker]
                rows.append(row)
            draft = save(name + "-" + request.stem, {"results": rows})
            capture("investigate", "review-bundle-finalize", "--bundle", request, "--draft", draft,
                    "--source-root", source, "--journal-dir", root / (name + "-citations"),
                    "--output", output / "responses" / request.name)

        admission = ["--reviewer", reviewer]
        if not keep_conflict:
            admission += ["--work-package", save(name + "-work", work)]
        if selected != planned:
            admission += ["--allow-partial", "true"]
        if not keep_conflict and any(payload["expected_parents"].values()):
            report = run("report", "--run", output, "--source-root", source, "--reviewer", reviewer)
            supersessions = []
            for row in report["decision_records"]:
                parents = payload["expected_parents"].get(row["response"]["review_id"], [])
                if parents and parents != [row["decision_id"]]:
                    supersessions.append({"decision_id": row["decision_id"], "parents": parents,
                                          "reason": "Rechecked the nominated fixture decision."})
            if supersessions:
                admission += ["--supersessions", save(name + "-supersessions", supersessions)]
        command = ("state", "record", "--project-run", project_run, "--claim", claim, "--run", output,
                   "--operation-key", "record-" + name, *admission, *options)
        result = run(*command)
        if retry:
            replay = run(*command)
            assert replay["replayed"] and replay["result"] == result["result"], replay
        return result

    def close(name, admission, claim, *options):
        return save(name + "-close", run("state", "end", "--project-run", admission["project_run"],
                                        "--claim", claim, "--status", "auto", "--operation-key", "end-" + name, *options))

    plan = run("state", "plan-template", "--project-run", project, "--policy", "value", "--selection", "all")
    assert "runtime" not in plan, plan
    ids = list(plan["selected_review_ids"])
    assert len(set(ids)) == len(ids) == 2, plan
    plan["selected_review_ids"].pop()
    plan.setdefault("deferred_review_ids", {})[ids[1]] = "Deferred until Comprehensive."
    owner = save("owner", run("state", "claim", "--project-run", project, "--attempt-id", "value",
                              "--expected-generation", "0", "--operation-key", "claim-value"))
    run("state", "plan", "--project-run", project, "--claim", owner, "--input", save("plan", plan),
        "--operation-key", "value-plan")
    value = close("value", record("value", "value", project, owner, ids[:1], ids[:1]), owner)
    original = value.read_bytes()
    value_receipt = json.loads(original)
    assert value_receipt["result"]["status"] == "finished"
    value_project = value_receipt["project_run"]
    value_status = run("state", "status", "--project-run", value_project)["completion"]
    assert value_status["review_work_complete"] and ids[1] in value_status["deferred_review_ids"]
    assert value_status["status"] == "complete_with_limits" and not value_status["verification_complete"]
    export = capture("memory", "export", "--close-receipt", value)
    baseline = capture("memory", "review-delta", "--close-receipt", value)
    saved = {path: path.read_bytes() for path in (inventory / "inventory.json", inventory / "scan-cache.json",
                                                  inventory / "overview.json")}
    view = run("investigate", "review-inventory-list", "--inventory", inventory,
               "--selection", "comprehensive", "--group-by", "handoff")
    assert view["group_count"] == 1 and sorted(view["groups"][0]["review_ids"]) == sorted(ids), view
    assert all(path.read_bytes() == original_bytes for path, original_bytes in saved.items())
    delta = run("memory", "review-delta", "--project-run", project,
                "--baseline", save("baseline", json.loads(baseline)))
    assert sorted(row["review_id"] for row in delta["reviews"]) == sorted(ids)
    assert all(row["disposition"] == "recheck" for row in delta["reviews"])
    follow = run("state", "claim", "--close-receipt", value, "--policy", "comprehensive",
                 "--attempt-id", "continuation", "--operation-key", "continue")
    extension = save("extend", follow)
    more = close("comprehensive", record("comprehensive", "comprehensive", value_project, extension, ids, ids[1:]),
                 extension, "--prepare-fast", "true")
    comprehensive = json.loads(more.read_bytes())
    assert comprehensive["result"]["status"] == "incomplete"
    assert comprehensive["result"]["next_action"] == "screen_fast"
    assert [row["review_id"] for row in comprehensive["fast_screen"]["eligible"]] == ids[1:]
    assert comprehensive["fast_screen"]["eligible"][0]["checks"] == [pending_check]
    assert comprehensive["fast_screen"]["eligible"][0]["blockers"] == []
    assert comprehensive["fast_screen"]["blocked"] == []
    broader_status = run("state", "status", "--project-run", comprehensive["project_run"])["completion"]
    assert broader_status["missing_or_conflicting_review_ids"] == ids[:1]
    audit = run("state", "claim", "--close-receipt", more, "--fast-review-ids", ids[1],
                "--attempt-id", "audit", "--operation-key", "claim-fast")
    audit_owner = save("audit", audit)
    fast = close("fast", record("fast", "comprehensive", comprehensive["project_run"], audit_owner, ids[1:], ids[1:],
                                resolved=True),
                 audit_owner)
    audited = json.loads(fast.read_bytes())
    assert audited["result"]["fast_review_ids"] == ids[1:]
    report = run("report", "--close-receipt", more)
    assert [row["response"]["review_id"] for row in report["decision_records"]] == ids[1:]
    assert report["decision_records"][0]["response"]["decision"] == "needs_review"
    assert run("report", "--close-receipt", fast)["decision_records"][0]["response"]["decision"] == "not_issue"
    status = run("state", "status", "--project-run", audited["project_run"])["completion"]
    assert status["audit_mode"] == "fast" and status["review_work_complete"]
    assert not status["pending_review_ids"] and status["verification_complete"]
    assert value.read_bytes() == original
    assert export == capture("memory", "export", "--close-receipt", value)
    assert baseline == capture("memory", "review-delta", "--close-receipt", value)

    inline_config = save("inline-config", {"repository_key": "fixture:handoffs-inline", "stream": "inline"})
    inline_inventory = root / "inline-inventory"
    run("project", "prepare", source, "--config", inline_config, "--output", inline_inventory)
    inventory = inline_inventory
    inline_project = inventory / "project-run.json"
    inline_plan = run("state", "plan-template", "--project-run", inline_project, "--policy", "value", "--selection", "all")
    all_ids = inline_plan["selected_review_ids"][:]
    inline_plan["deferred_review_ids"][inline_plan["selected_review_ids"].pop()] = "Scheduled for Comprehensive."
    inline_owner = save("inline-owner", run("state", "claim", "--project-run", inline_project,
                         "--attempt-id", "inline", "--expected-generation", "0", "--operation-key", "claim-inline"))
    initial = run("state", "plan", "--project-run", inline_project, "--claim", inline_owner,
                  "--input", save("inline-plan", inline_plan), "--operation-key", "plan-inline")
    partial = record("inline-partial", "value", inline_project, inline_owner, all_ids[:1], [],
                     "--continue-with", "comprehensive")
    assert partial["result"]["handoff"]["next_action"] == "continue_value"
    inline = record("inline-value", "value", inline_project, inline_owner, all_ids[:1], all_ids[:1],
                    "--continue-with", "comprehensive", retry=True)
    handoff = inline["result"]["handoff"]
    assert handoff["value_plan_id"] == initial["result"]["plan_id"]
    assert handoff["value_status"] == "complete_with_limits" and handoff["next_action"] == "continue_comprehensive"
    work = run("state", "work", "--project-run", inline["project_run"], "--claim", inline_owner)["payload"]
    assert work["generation"] == inline["result"]["generation"] == 1
    assert work["plan_id"] == handoff["comprehensive_plan_id"] and work["policy"] == "comprehensive"
    assert work["planned_review_ids"] == all_ids
    status = run("state", "status", "--project-run", inline["project_run"])["completion"]
    assert status["pending_review_ids"] == all_ids[:1] and status["missing_or_conflicting_review_ids"] == all_ids[1:]
    conflict = record("inline-conflict", "comprehensive", inline["project_run"], inline_owner,
                      all_ids, all_ids, keep_conflict=True, blocker=deployment_blocker)
    screened = json.loads(close("inline", conflict, inline_owner, "--prepare-fast", "true").read_bytes())["fast_screen"]
    assert [row["review_id"] for row in screened["eligible"]] == all_ids[1:]
    assert [row["review_id"] for row in screened["blocked"]] == all_ids[:1]
    assert screened["blocked"][0]["reason"] == "decision_is_not_the_sole_current_head"
    for row in screened["eligible"] + screened["blocked"]:
        assert row["checks"] == [pending_check] and row["blockers"] == [deployment_blocker]


def check_delta(scanner, root):
    """Resume retained C# triage after an inline handoff and a partial close."""
    root.mkdir()
    source = root / "base"
    source.mkdir()
    env = dict(os.environ, APPSECTARIUM_STATE_HOME=str(root / "state"))

    def write(directory, name, suffix=""):
        (directory / f"{name}Controller.cs").write_text(
            f"class {name}Controller {{\n    [HttpPost]\n    public void Update{name}(int id) {{\n"
            f"        Save(id);\n    }}\n    private static void Save(int id) {{ }}\n}}\n{suffix}", encoding="utf-8")

    def capture(*args):
        return subprocess.check_output([scanner, *args], env=env)

    def run(*args):
        return json.loads(capture(*args))

    def save(name, value):
        path = root / (name + ".json")
        path.write_text(json.dumps(value), encoding="utf-8")
        return path

    def prepare(directory, label):
        inventory = root / label
        run("project", "prepare", directory, "--config", config, "--output", inventory)
        entries = json.loads((inventory / "inventory.json").read_bytes())["entries"]
        return inventory, {row["path"].removesuffix("Controller.cs"): row["review_id"] for row in entries}

    def record(stage, examples, *flags, verify=False, reject=False):
        bundles = root / stage
        selection = {ids[name]: name for name in examples}
        selected = ",".join(selection)
        work = None if reject else run("state", "work", "--project-run", project, "--claim", owner, "--review-ids", selected)
        run("investigate", "review-bundles", source, "--inventory", inventory, "--review-ids", selected, "--output", bundles)
        for request in (bundles / "requests").glob("*.json"):
            results = []
            for review in json.loads(request.read_bytes())["review_ids"]:
                name = selection[review]
                pending = (name == "Pending" or name == "New") and not verify
                row = {"review_id": review, "decision": "needs_review" if pending else "not_issue",
                       "confidence": "medium" if pending else "high", "summary": "Fixture review of a local no-op.",
                       "reason": "The fixture method has no external effect.",
                       "checks": [pending_question] if pending else [],
                       "evidence": [{"path": f"{name}Controller.cs", "start_line": 3, "end_line": 6}]}
                if name == "Stable":
                    row["source_leads"] = [{"question": "Which caller contract governs the helper's identifier?",
                                            "security_relevance": "An identifier contract may govern caller validation.",
                                            "distinct_from_review": "The helper's caller contract is a separate check.",
                                            "evidence": {"path": "StableController.cs", "start_line": 6, "end_line": 6}}]
                results.append(row)
            capture("investigate", "review-bundle-finalize", "--bundle", request,
                    "--draft", save(stage + "-" + request.stem, {"results": results}), "--source-root", source,
                    "--journal-dir", root / (stage + "-evidence"), "--output", bundles / "responses" / request.name)
        command = ["state", "record", "--project-run", project, "--claim", owner, "--run", bundles,
                   "--operation-key", stage, *flags]
        if reject:
            failure("outside the pinned review scope", *command)
            return None
        command += ["--work-package", save(stage + "-work", work)]
        parents = work["payload"]["expected_parents"]
        report = run("report", "--run", bundles, "--source-root", source)
        links = []
        for row in report.get("decision_records", []):
            decision = row["decision_id"]
            previous = parents[row["response"]["review_id"]]
            if previous and previous != [decision]:
                links.append({"decision_id": decision, "parents": previous, "reason": "Read the exact fixture source."})
        if links:
            command += ["--supersessions", save(stage + "-links", links)]
        return run(*command)

    def failure(diagnostic, *args):
        result = subprocess.run([scanner, *args], capture_output=True, text=True, env=env)
        assert result.returncode != 0 and diagnostic in result.stderr, (args, result.stderr, result.stdout)

    pending_question = "Confirm whether the fixture is used by an application."
    for name in ("Stable", "Changed", "Pending", "Unreviewed"):
        write(source, name)
    config = save("config", {"repository_key": "fixture:continuous-delta", "stream": "review"})
    inventory, ids = prepare(source, "base-inventory")
    assert set(ids) == {"Stable", "Changed", "Pending", "Unreviewed"}, ids
    project = inventory / "project-run.json"
    draft = run("state", "plan-template", "--project-run", project, "--policy", "value", "--selection", "all")
    draft["selected_review_ids"] = [ids["Stable"]]
    draft["deferred_review_ids"] = {review: "Scheduled for Comprehensive." for name, review in ids.items() if name != "Stable"}
    owner = save("owner", run("state", "claim", "--project-run", project, "--attempt-id", "delta-base",
                              "--operation-key", "claim", "--expected-generation", "0"))
    run("state", "plan", "--project-run", project, "--claim", owner, "--input", save("plan", draft), "--operation-key", "plan")
    value = record("value", ["Stable"], "--continue-with", "comprehensive")
    assert value["result"]["handoff"]["next_action"] == "continue_comprehensive"
    value_report = json.loads(Path(value["project_run"]).with_name("findings.json").read_bytes())
    assert [lead["origin_review_id"] for lead in value_report["reviewer_origin_leads"]] == [ids["Stable"]]
    broader = record("comprehensive", ["Changed", "Pending"])
    close = save("base-close", run("state", "end", "--project-run", broader["project_run"], "--claim", owner,
                                  "--status", "auto", "--operation-key", "close", "--prepare-fast", "true"))
    frozen_close = close.read_bytes()
    assert json.loads(frozen_close)["result"]["status"] == "incomplete"
    original_export = capture("memory", "export", "--close-receipt", close)
    assert {row["review_id"] for row in json.loads(original_export)["assessments"]} == {ids[n] for n in ("Stable", "Changed", "Pending")}
    baseline_bytes = capture("memory", "review-delta", "--close-receipt", close)
    baseline = save("baseline", json.loads(baseline_bytes))
    unchanged = run("memory", "review-delta", "--project-run", project, "--baseline", baseline)
    assert set(unchanged["review_ids_to_recheck"]) == {ids["Pending"], ids["Unreviewed"]}, unchanged["review_ids_to_recheck"]
    assert unchanged["review_queue"] == {"initial_review": [ids["Unreviewed"]], "follow_up": [ids["Pending"]], "revalidate": []}
    assert unchanged["affected_review_ids"] == []
    prior = {row["review_id"]: row for row in unchanged["reviews"]}
    assert prior[ids["Stable"]]["next_action"] == "retain"
    assert prior[ids["Pending"]]["dependencies"]["questions"] == [{"kind": "check", "text": pending_question}]

    head = root / "head"
    shutil.copytree(source, head)
    write(head, "Changed", "// A change to the reviewed file.\n")
    write(head, "New")
    (head / "Labels.cs").write_text('static class Labels { public const string Title = "Summary"; }\n', encoding="utf-8")
    head_inventory, current_ids = prepare(head, "head-inventory")
    assert current_ids["Changed"] == ids["Changed"], current_ids
    delta = run("memory", "review-delta", "--project-run", head_inventory / "project-run.json", "--baseline", baseline)
    reviews = {row["review_id"]: row for row in delta["reviews"]}
    assert set(delta["review_ids_to_recheck"]) == {current_ids[n] for n in ("Changed", "Pending", "Unreviewed", "New")}, reviews
    assert set(delta["review_queue"]["initial_review"]) == {current_ids["Unreviewed"], current_ids["New"]}
    assert delta["review_queue"]["follow_up"] == [current_ids["Pending"]]
    assert delta["review_queue"]["revalidate"] == [current_ids["Changed"]]
    assert set(delta["affected_review_ids"]) == {current_ids["Changed"], current_ids["New"]}
    assert delta["changed_paths"] == {"added": ["Labels.cs", "NewController.cs"],
                                      "modified": ["ChangedController.cs"], "removed": []}
    assert reviews[current_ids["Stable"]]["disposition"] == "dependencies_unchanged"
    assert "file_dependency_changed" in reviews[current_ids["Changed"]]["reasons"]
    assert "baseline_pending" in reviews[current_ids["Pending"]]["reasons"]
    assert "baseline_unassessed" in reviews[current_ids["Unreviewed"]]["reasons"]
    assert "new_or_unmatched_review" in reviews[current_ids["New"]]["reasons"]

    linked_source = root / "linked"
    shutil.copytree(head, linked_source)
    (linked_source / "StableCaller.cs").write_text(
        "class StableCaller { void Run(StableController c) { c.UpdateStable(0); } }\n", encoding="utf-8")
    linked_inventory, _ = prepare(linked_source, "linked-inventory")
    linked = run("memory", "review-delta", "--project-run", linked_inventory / "project-run.json", "--baseline", baseline)
    stable = next(row for row in linked["reviews"] if row["review_id"] == current_ids["Stable"])
    assert "reference_dependency_changed" in stable["reasons"], stable
    assert close.read_bytes() == frozen_close
    assert capture("memory", "export", "--close-receipt", close) == original_export
    assert capture("memory", "review-delta", "--close-receipt", close) == baseline_bytes

    archive = root / "case.json"
    run("memory", "case-export", "--project-run", project, "--output", archive)
    restored_source = root / "restored"
    shutil.copytree(source, restored_source)
    env["APPSECTARIUM_STATE_HOME"] = str(root / "restored-state")
    restored_inventory, _ = prepare(restored_source, "restored-inventory")
    restored = restored_inventory / "project-run.json"
    run("memory", "case-restore", "--project-run", restored, "--input", archive)
    assert run("memory", "review-delta", "--project-run", restored, "--baseline", baseline) == unchanged
    round_trip = root / "restored-case.json"
    run("memory", "case-export", "--project-run", restored, "--output", round_trip)
    assert round_trip.read_bytes() == archive.read_bytes()

    source, inventory, ids = head, head_inventory, current_ids
    head_project = project = head_inventory / "project-run.json"
    queue = delta["affected_review_ids"]
    scope_file = save("review-scope", queue)
    next_owner = save("next-owner", run("state", "claim", "--project-run", head_project, "--attempt-id", "delta-head",
                                        "--expected-generation", "1", "--operation-key", "claim-head"))
    owner = next_owner
    next_plan = run("state", "plan-template", "--project-run", head_project, "--policy", "value", "--scope-review-ids", scope_file)
    next_plan["selected_review_ids"] = [ids["New"]]
    next_plan["deferred_review_ids"] = {ids["Changed"]: "Resume after checking the new operation."}
    run("state", "plan", "--project-run", head_project, "--claim", next_owner,
        "--input", save("next-plan", next_plan), "--operation-key", "plan-head")
    work = run("state", "work", "--project-run", head_project, "--claim", next_owner)["payload"]
    assert work["scoped_review_ids"] == queue and work["review_ids"] == [ids["New"]]
    failure("selected in the current plan", "state", "work", "--project-run", project,
            "--claim", owner, "--review-ids", ids["Unreviewed"])
    first = record("delta-new", ["New"], "--continue-with", "comprehensive")
    assert first["result"]["handoff"]["next_action"] == "continue_comprehensive"
    work = run("state", "work", "--project-run", head_project, "--claim", next_owner)["payload"]
    assert work["policy"] == "comprehensive" and work["scoped_review_ids"] == queue and work["review_ids"] == queue
    unscoped = run("state", "plan-template", "--project-run", head_project, "--policy", "comprehensive")
    failure("preserve the pinned review scope", "state", "plan", "--project-run", head_project, "--claim", next_owner,
            "--operation-key", "expand-outside-scope", "--expected-plan-id", work["plan_id"],
            "--input", save("out-of-scope-plan", unscoped))
    record("delta-outside", ["Unreviewed"], reject=True)
    broader = record("delta-changed", ["Changed"])
    current = run("state", "status", "--project-run", head_project)["completion"]
    assert set(current["outside_scope_review_ids"]) == {ids["Stable"], ids["Pending"], ids["Unreviewed"]}
    assert current["review_work_complete"] and current["pending_review_ids"] == [ids["New"]]
    before = save("delta-close", run("state", "end", "--project-run", broader["project_run"], "--claim", owner,
                                    "--status", "auto", "--operation-key", "delta-close"))
    assert json.loads(before.read_bytes())["result"]["scoped_review_ids"] == queue
    source_plan = run("investigate", "source-review-plan", "--close-receipt", before)
    assert source_plan["selected_review_ids"] == queue
    assert {window["path"] for a in source_plan["assignments"] for window in a["windows"]} == {"ChangedController.cs", "NewController.cs"}
    source_check = run("investigate", "source-review-check", source, "--inventory", inventory,
                       "--source-plan", save("scoped-source-plan", source_plan),
                       "--input", save("scoped-source-check", {"inspected": [], "proposals": []}))
    assert source_check["source_validated_questions"] == 0
    original_report = capture("report", "--close-receipt", before)
    delta_export = capture("memory", "export", "--close-receipt", before)
    delta_snapshot = capture("memory", "review-delta", "--close-receipt", before)
    failure("selected in the parent plan", "state", "claim", "--close-receipt", before, "--verify-review-ids", ids["Unreviewed"],
            "--attempt-id", "delta-outside", "--operation-key", "claim-outside")
    # New was admitted in the first batch, while the close receipt points at the last batch.
    owner = save("verification-owner", run("state", "claim", "--close-receipt", before, "--verify-review-ids", ids["New"],
                                           "--attempt-id", "delta-verify", "--operation-key", "claim-verify"))
    verified_work = run("state", "work", "--project-run", project, "--claim", owner)["payload"]
    assert verified_work["scoped_review_ids"] == queue and verified_work["review_ids"] == [ids["New"]]
    result = record("delta-verify", ["New"], verify=True)
    after = save("verified-close", run("state", "end", "--project-run", result["project_run"], "--claim", owner,
                                      "--status", "auto", "--operation-key", "verified-close"))
    assert run("report", "--close-receipt", after)["decision_records"][0]["response"]["decision"] == "not_issue"
    assert run("investigate", "source-review-plan", "--close-receipt", after)["selected_review_ids"] == [ids["New"]]
    assert run("state", "status", "--project-run", project)["completion"]["verification_complete"]
    assert capture("report", "--close-receipt", before) == original_report
    assert capture("memory", "export", "--close-receipt", before) == delta_export
    assert capture("memory", "review-delta", "--close-receipt", before) == delta_snapshot

    owner = save("empty-owner", run("state", "claim", "--project-run", project, "--retry", "true",
                                    "--expected-generation", "3", "--attempt-id", "empty", "--operation-key", "claim-empty"))
    empty_plan = run("state", "plan-template", "--project-run", project,
                     "--scope-review-ids", save("empty-scope", []), "--policy", "comprehensive")
    assert empty_plan["scoped_review_ids"] == empty_plan["selected_review_ids"] == []
    run("state", "plan", "--project-run", project, "--claim", owner, "--input", save("empty-plan", empty_plan),
        "--operation-key", "plan-empty")
    empty = record("empty", [])
    empty_close = save("empty-close", run("state", "end", "--project-run", empty["project_run"], "--claim", owner,
                                         "--status", "auto", "--operation-key", "close-empty"))
    owner = save("resumed-empty", run("state", "claim", "--close-receipt", empty_close, "--attempt-id", "resume-empty",
                                     "--operation-key", "claim-resume-empty"))
    empty_work = run("state", "work", "--project-run", project, "--claim", owner)["payload"]
    assert empty_work["scoped_review_ids"] == empty_work["review_ids"] == []


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        scanner = Path(sys.argv[1]).resolve()
        check(scanner, Path(directory))
        check_delta(scanner, Path(directory) / "delta")
