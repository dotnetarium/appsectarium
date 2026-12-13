"""Exercise grouped Value, Comprehensive, and Fast reviews through the packaged CLI."""

import json
import os
from pathlib import Path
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

    def record(name, policy, project_run, claim, planned, selected, *options, retry=False, keep_conflict=False):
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
            draft = save(name + "-" + request.stem, {"results": [
                {"review_id": review_id, "decision": "needs_review", "confidence": "medium",
                 "summary": summary,
                 "reason": "The call uses an injected logging interface.",
                 "checks": ["Confirm the registered provider's handling of the message."],
                 "evidence": [{"path": "Report.cs", "start_line": 3, "end_line": 3}]}
                for review_id in ids
            ]})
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
    assert comprehensive["fast_screen"]["blocked"] == []
    broader_status = run("state", "status", "--project-run", comprehensive["project_run"])["completion"]
    assert broader_status["missing_or_conflicting_review_ids"] == ids[:1]
    audit = run("state", "claim", "--close-receipt", more, "--fast-review-ids", ids[1],
                "--attempt-id", "audit", "--operation-key", "claim-fast")
    audit_owner = save("audit", audit)
    fast = close("fast", record("fast", "comprehensive", comprehensive["project_run"], audit_owner, ids[1:], ids[1:]),
                 audit_owner)
    audited = json.loads(fast.read_bytes())
    assert audited["result"]["fast_review_ids"] == ids[1:]
    report = run("report", "--close-receipt", more)
    assert [row["response"]["review_id"] for row in report["decision_records"]] == ids[1:]
    status = run("state", "status", "--project-run", audited["project_run"])["completion"]
    assert status["audit_mode"] == "fast" and status["review_work_complete"]
    assert not status["verification_complete"]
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
                      all_ids, all_ids, keep_conflict=True)
    screened = json.loads(close("inline", conflict, inline_owner, "--prepare-fast", "true").read_bytes())["fast_screen"]
    assert [row["review_id"] for row in screened["eligible"]] == all_ids[1:]
    assert [row["review_id"] for row in screened["blocked"]] == all_ids[:1]
    assert screened["blocked"][0]["reason"] == "decision_is_not_the_sole_current_head"


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(sys.argv[1]).resolve(), Path(directory))
