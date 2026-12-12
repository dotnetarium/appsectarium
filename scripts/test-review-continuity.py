"""Exercise a grouped Value → Comprehensive follow-up through the packaged CLI."""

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

    def run(*args):
        return json.loads(subprocess.check_output([scanner, *args], env=env))

    def save(name, value):
        path = root / (name + ".json")
        path.write_text(json.dumps(value), encoding="utf-8")
        return path

    inventory = root / "inventory"
    project = inventory / "project-run.json"
    config = save("config", {"repository_key": "fixture:handoffs", "stream": "main"})
    run("project", "prepare", source, "--config", config, "--output", inventory)

    def close(policy, claim, expected):
        work = run("state", "work", "--project-run", project, "--claim", claim)["payload"]
        assert work["policy"] == policy and work["planned_review_ids"] == expected, work
        output = root / policy
        manifest = run("investigate", "review-bundles", source, "--output", output,
                       "--inventory", inventory, "--review-ids", ",".join(expected))
        assert manifest["review_count"] == len(expected)
        record = run("state", "record", "--project-run", project, "--claim", claim, "--run", output,
                     "--allow-partial", "true", "--operation-key", "record-" + policy)
        return save(policy + "-close", run("state", "end", "--project-run", record["project_run"],
                                          "--claim", claim, "--status", "finished", "--operation-key", "end-" + policy))

    plan = run("state", "plan-template", "--project-run", project, "--policy", "value", "--selection", "all")
    ids = list(plan["selected_review_ids"])
    assert len(set(ids)) == len(ids) == 2, plan
    plan["selected_review_ids"].pop()
    plan.setdefault("deferred_review_ids", {})[ids[1]] = "Deferred until Comprehensive."
    owner = save("owner", run("state", "claim", "--project-run", project, "--attempt-id", "value",
                              "--expected-generation", "0", "--operation-key", "claim-value"))
    run("state", "plan", "--project-run", project, "--claim", owner, "--input", save("plan", plan),
        "--operation-key", "value-plan")
    value = close("value", owner, ids[:1])
    original = value.read_bytes()
    export = run("memory", "export", "--close-receipt", value)
    baseline = run("memory", "review-delta", "--close-receipt", value)
    saved = {path: path.read_bytes() for path in (inventory / "inventory.json", inventory / "scan-cache.json",
                                                  inventory / "overview.json")}
    view = run("investigate", "review-inventory-list", "--inventory", inventory,
               "--selection", "comprehensive", "--group-by", "handoff")
    assert view["group_count"] == 1 and sorted(view["groups"][0]["review_ids"]) == sorted(ids), view
    assert all(path.read_bytes() == original_bytes for path, original_bytes in saved.items())
    delta = run("memory", "review-delta", "--project-run", project, "--baseline", save("baseline", baseline))
    assert sorted(row["review_id"] for row in delta["reviews"]) == sorted(ids)
    assert all(row["disposition"] == "recheck" for row in delta["reviews"])
    follow = run("state", "claim", "--close-receipt", value, "--policy", "comprehensive",
                 "--attempt-id", "continuation", "--operation-key", "continue")
    more = close("comprehensive", save("extend", follow), ids)
    assert value.read_bytes() == original
    assert export == run("memory", "export", "--close-receipt", value)
    assert baseline == run("memory", "review-delta", "--close-receipt", value)
    reviews = run("memory", "review-delta", "--close-receipt", more)["reviews"]
    assert sorted(row["review_id"] for row in reviews) == sorted(ids)


if __name__ == "__main__":
    with TemporaryDirectory() as directory:
        check(Path(sys.argv[1]).resolve(), Path(directory))
