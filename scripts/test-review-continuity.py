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

    def close(name, policy, project_run, claim, planned, selected, status="finished"):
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
            draft = save(name + "-" + request.stem, {"results": [
                {"review_id": review_id, "decision": "needs_review", "confidence": "medium",
                 "summary": "The fixture leaves the logging provider unspecified.",
                 "reason": "The call uses an injected logging interface.",
                 "checks": ["Confirm the registered provider's handling of the message."],
                 "evidence": [{"path": "Report.cs", "start_line": 3, "end_line": 3}]}
                for review_id in ids
            ]})
            capture("investigate", "review-bundle-finalize", "--bundle", request, "--draft", draft,
                    "--source-root", source, "--journal-dir", root / (name + "-citations"),
                    "--output", output / "responses" / request.name)

        admission = ["--reviewer", reviewer, "--work-package", save(name + "-work", work)]
        if selected != planned:
            admission += ["--allow-partial", "true"]
        if any(payload["expected_parents"].values()):
            report = run("report", "--run", output, "--source-root", source, "--reviewer", reviewer)
            supersessions = []
            for row in report["decision_records"]:
                parents = payload["expected_parents"].get(row["response"]["review_id"], [])
                if parents and parents != [row["decision_id"]]:
                    supersessions.append({"decision_id": row["decision_id"], "parents": parents,
                                          "reason": "Rechecked the nominated fixture decision."})
            if supersessions:
                admission += ["--supersessions", save(name + "-supersessions", supersessions)]
        record = run("state", "record", "--project-run", project_run, "--claim", claim, "--run", output,
                     "--operation-key", "record-" + name, *admission)
        return save(name + "-close", run("state", "end", "--project-run", record["project_run"],
                                        "--claim", claim, "--status", status, "--operation-key", "end-" + name))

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
    value = close("value", "value", project, owner, ids[:1], ids[:1])
    original = value.read_bytes()
    value_project = json.loads(original)["project_run"]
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
    more = close("comprehensive", "comprehensive", value_project, save("extend", follow), ids, ids[1:],
                 status="incomplete")
    comprehensive = json.loads(more.read_bytes())
    assert comprehensive["result"]["status"] == "incomplete"
    broader_status = run("state", "status", "--project-run", comprehensive["project_run"])["completion"]
    assert broader_status["missing_or_conflicting_review_ids"] == ids[:1]
    audit = run("state", "claim", "--close-receipt", more, "--fast-review-ids", ids[1],
                "--attempt-id", "audit", "--operation-key", "claim-fast")
    fast = close("fast", "comprehensive", comprehensive["project_run"], save("audit", audit), ids[1:], ids[1:])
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


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(sys.argv[1]).resolve(), Path(directory))
