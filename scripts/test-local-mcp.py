"""Verify CLI parity, on-demand skills, and review persistence across MCP restarts."""

import argparse
import base64
import hashlib
import json
import os
from pathlib import Path
from queue import Empty, Queue
import subprocess
from tempfile import TemporaryDirectory, TemporaryFile
from threading import Thread
from urllib.parse import quote


SKILLS_EXTENSION = "io.modelcontextprotocol/skills"


def check_skill(send, hello, skill):
    assert SKILLS_EXTENSION in hello["capabilities"]["extensions"], hello
    assert "resources" in hello["capabilities"], hello
    uri = "skill://mehscan-security/SKILL.md"
    entries = send("skills/list")["skills"]
    assert len(entries) == 1, entries
    entry = entries[0]
    assert entry["uri"] == uri and entry["frontmatter"]["name"] == "mehscan-security", entry
    assert entry["frontmatter"]["description"], entry
    assert send("skills/get", {"uri": uri})["skill"] == entry
    assert set(entry) == {"uri", "frontmatter", "resources"}, entry
    manifest = {resource["uri"]: resource for resource in entry["resources"]}
    prefix = uri.removesuffix("SKILL.md")
    files = {prefix + quote(path.relative_to(skill).as_posix()): path
             for path in skill.rglob("*") if path.is_file()}
    assert set(manifest) == set(files), set(manifest) ^ set(files)
    for address, path in files.items():
        bytes_on_disk = path.read_bytes()
        assert manifest[address] == {
            "uri": address,
            "digest": "sha256:" + hashlib.sha256(bytes_on_disk).hexdigest(),
            "size": len(bytes_on_disk),
        }, address
    for relative in ["SKILL.md", "references/worker-api.md", "references/second-pass-review.md",
                     "references/package/docs/review-worker.md", "scripts/codex_reviewer.py"]:
        address = prefix + relative
        contents, = send("resources/read", {"uri": address})["contents"]
        received = contents["text"].encode("utf-8") if "text" in contents else base64.b64decode(contents["blob"])
        assert received == files[address].read_bytes(), address
    send("resources/read", {"uri": prefix + "../Example.cs"}, error=-32002)
    send("resources/read", {"uri": (skill.parent.parent / "release-manifest.json").as_uri()}, error=-32002)


def exchange(server, tool_names, verify, *, skills=False, interrupt=False):
    request_id = 0
    lines = Queue()

    def read_output():
        for line in server.stdout:
            lines.put(line)
        lines.put(None)

    Thread(target=read_output, daemon=True).start()

    def send(method, params=None, notification=False, error=None):
        nonlocal request_id
        message = {"jsonrpc": "2.0", "method": method}
        if params is not None:
            message["params"] = params
        if not notification:
            request_id += 1
            message["id"] = request_id
        server.stdin.write((json.dumps(message) + "\n").encode())
        server.stdin.flush()
        if notification:
            return None
        while True:
            try:
                line = lines.get(timeout=30)
            except Empty as error:
                raise AssertionError(f"MCP timed out replying to {method} {params or ''}") from error
            if line is None:
                raise AssertionError(f"MCP server closed before replying to {method} {params or ''}")
            response = json.loads(line)
            if response.get("id") == request_id:
                if error is not None:
                    assert response.get("error", {}).get("code") == error, response
                    return None
                assert response.get("error") is None, response
                return response["result"]

    hello = send("initialize", {
        "protocolVersion": "2025-11-25",
        "capabilities": {"extensions": {SKILLS_EXTENSION: {}}} if skills else {},
        "clientInfo": {"name": "appsectarium-package-smoke", "version": "1"},
    })
    assert hello["serverInfo"]["name"] == "appsectarium", hello
    send("notifications/initialized", notification=True)
    listed = send("tools/list")
    assert {tool["name"] for tool in listed["tools"]} == set(tool_names), listed
    result = verify(send, hello)
    if interrupt:
        server.kill()
        assert server.wait(timeout=10) != 0, "MCP server was not interrupted"
    else:
        server.stdin.close()
        assert server.wait(timeout=10) == 0, "MCP shutdown failed"
    assert lines.get(timeout=10) is None, "MCP wrote surplus data on shutdown"
    return result


def call_tool(send, name, arguments):
    response = send("tools/call", {"name": name, "arguments": arguments})
    assert response.get("isError") is not True, response
    return response["structuredContent"]


def check_tools(send, expected):
    for name, (arguments, result) in expected.items():
        actual = call_tool(send, name, arguments)
        assert actual == result, (name, actual)
    invalid = send("tools/call", {"name": "source_excerpt", "arguments": {
        "path": "../outside.cs", "start_line": 1, "end_line": 1,
    }})
    assert invalid.get("isError") is True, invalid
    invalid = send("tools/call", {"name": "scan_candidates", "arguments": {"include_tests": "false"}})
    assert invalid.get("isError") is True, invalid


def review_model(repository, fingerprint, plan_id, path):
    return {
        "schema_version": 1, "repository_key": repository, "source_revision": fingerprint,
        "model_id": "example-policy", "revision": "r1", "parent_revision": None,
        "origin": {"kind": "comprehensive_follow_up", "author": "package-smoke",
                   "run_id": "mcp-smoke", "parent_attempt_id": "mcp-smoke",
                   "plan_id": plan_id, "checkpoint_id": "initial"},
        "scope": {"description": "Example name policy", "deployment": None, "coverage_limits": [],
                  "state": "planned", "stop_reason": None},
        "flows": [{
            "id": "example-name", "actor": None, "authority": None, "entry_point": path.name,
            "data": [], "trust_boundary": None, "protected_effect": "Display the configured name",
            "expected_control": None, "assumptions": [],
            "members": [{"site_id": "Example.Name", "evidence_ids": ["name-source"], "exception": None}],
            "disposition": "investigate", "reason": "Check the source and deployment separately.",
            "evidence_ids": ["name-source"], "check_ids": ["name", "deployment"],
            "reopen_when": "The name or deployed version changes.",
        }],
        "checks": [
            {"id": "name", "revision": "n1", "parent_revision": None, "kind": "review_question",
             "question": "Does Example return the revised name?", "deployment": None,
             "status": "unstarted", "answer": None, "missing_fact": None,
             "evidence_ids": ["name-source"], "review_ids": []},
            {"id": "deployment", "revision": "d1", "parent_revision": None, "kind": "review_question",
             "question": "Does the deployment use this revision?", "deployment": None,
             "status": "deferred", "answer": None, "missing_fact": "The deployed revision.",
             "evidence_ids": ["name-source"], "review_ids": []},
        ],
        "evidence": [{"id": "name-source", "statement": "The Example name property.", "artifact": "source",
                      "path": path.name, "first_line": 1, "last_line": 1,
                      "sha256": hashlib.sha256(path.read_bytes()).hexdigest(), "deployment": None}],
    }


def check(scanner, root):
    source = root / "source"
    source.mkdir()
    example = source / "Example.cs"
    example.write_text('class Example { string Name => "before"; }\n', encoding="utf-8")

    def git(*arguments):
        subprocess.run(["git", "-C", str(source), "-c", "commit.gpgsign=false",
                        "-c", "core.hooksPath=", *arguments], check=True, capture_output=True, timeout=20)

    def cli(*arguments):
        call = subprocess.run([str(scanner), *map(str, arguments)], capture_output=True, timeout=30)
        assert call.returncode == 0, (arguments, call.stderr.decode(errors="replace"))
        return json.loads(call.stdout)

    def save(name, value):
        path = root / name
        path.write_text(json.dumps(value), encoding="utf-8")
        return path

    git("init", "--quiet")
    git("add", "Example.cs")
    git("-c", "user.name=Appsectarium", "-c", "user.email=smoke@example.invalid",
        "commit", "--quiet", "-m", "Source baseline")
    example.write_text('class Example { string Name => "after"; }\n', encoding="utf-8")
    repository = "fixture:mcp"
    config = save("project.json", {"repository_key": repository, "stream": "local"})
    inventory = root / "inventory"
    prepared = cli("project", "prepare", source, "--config", config, "--output", inventory)
    project = inventory / "project-run.json"
    assert prepared["memory"]["status"] == "captured", prepared
    bound = ("--project-run", project)
    claim = save("claim.json", cli("state", "claim", *bound, "--attempt-id", "mcp-smoke",
                                 "--expected-generation", "0", "--operation-key", "mcp-smoke-claim"))
    owned = (*bound, "--claim", claim)

    outside = subprocess.run(
        [str(scanner), "mcp", "stdio", "--source-root", str(root), "--project-run", str(project)],
        input=b"", capture_output=True, timeout=10,
    )
    assert outside.returncode == 2 and not outside.stdout, outside
    assert b"--project-run must refer to the bound source root" in outside.stderr, outside

    expected = {
        "scan_candidates": (
            {"changed_from": "HEAD", "diff_mode": "files"},
            cli("scan", source, "--changed-from", "HEAD", "--diff-mode", "files", "--format", "candidates"),
        ),
        "source_excerpt": (
            {"path": "Example.cs", "start_line": 1, "end_line": 1},
            cli("investigate", "source", source, "--path", "Example.cs", "--start-line", 1, "--end-line", 1),
        ),
        "review_status": ({}, cli("state", "status", "--project-run", project)),
    }
    server_args = [str(scanner), "mcp", "stdio", "--source-root", str(source), *map(str, bound)]
    skill = scanner.parent / "skills/mehscan-security"
    runtime = ("--skill-root", skill)
    location = json.loads(project.read_text(encoding="utf-8"))
    journal = Path(location["state_store"]) / "transactions.jsonl"
    database = Path(location["memory_store"])

    def checkpoint(model):
        revision = model["revision"]
        result = cli("state", "model-checkpoint", *owned, "--input", save(revision + ".json", model),
                     "--operation-key", "checkpoint-" + revision)
        return result["result"]["threat_model"]

    def first_session(send, _):
        check_tools(send, expected)
        value = cli("state", "plan-template", *bound, *runtime, "--policy", "value")
        recorded = cli("state", "plan", *owned, "--input", save("value.json", value), *runtime,
                       "--operation-key", "initial-plan")
        comprehensive = cli("state", "plan-template", *bound, *runtime, "--policy", "comprehensive")
        expanded = cli("state", "plan", *owned, "--input", save("comprehensive.json", comprehensive),
                       *runtime, "--expected-plan-id", recorded["result"]["plan_id"],
                       "--operation-key", "expanded-plan")
        model = review_model(repository, prepared["memory"]["capture"]["source_fingerprint"],
                             expanded["result"]["plan_id"], example)
        stored = checkpoint(model)
        fact = cli("memory", "knowledge-put", "--source-root", source, "--inventory", inventory,
                   "--input", save("fact.json", {"key": "display-name", "author": "package-smoke",
                                                 "origin": "source_observation", "source_paths": [example.name],
                                                 "statement": "Example declares the display name."}))
        status = call_tool(send, "review_status", {})
        assert status["sequence"] > expected["review_status"][1]["sequence"], status
        assert status["threat_model"] == stored, status
        assert set(stored["pending_check_ids"]) == {"name", "deployment"}, stored
        return model, status, fact["revision"]

    model, first_status, fact = check_server(server_args, expected, first_session)

    def check_archive(revision):
        archived = cli("memory", "model-list", "--source-root", source, "--inventory", inventory,
                       "--model", model["model_id"], "--revision", revision)
        assert archived["model"] == json.loads((root / (revision + ".json")).read_text(encoding="utf-8")), archived

    def interrupted_session(send, hello):
        check_skill(send, hello, skill)
        assert call_tool(send, "review_status", {}) == first_status
        check_archive("r1")
        model.update(revision="r2", parent_revision="r1")
        model["origin"]["checkpoint_id"] = "resumed"
        model["scope"]["state"] = "in_progress"
        model["checks"][0].update(revision="n2", parent_revision="n1", status="satisfied",
                                  answer="Example.Name returns the revised name.")
        stored = checkpoint(model)
        status = call_tool(send, "review_status", {})
        assert status["sequence"] > first_status["sequence"], status
        assert status["threat_model"] == stored and stored["pending_check_ids"] == ["deployment"], status
        return status, (journal.read_bytes(), database.read_bytes())

    latest, committed = check_server(server_args, expected, interrupted_session, skills=True, interrupt=True)
    assert (journal.read_bytes(), database.read_bytes()) == committed

    def restarted_session(send, _):
        assert call_tool(send, "review_status", {}) == latest
        check_archive("r1")
        check_archive("r2")
        work = cli("state", "work", *owned, *runtime)["payload"]
        assert work["plan_id"] == latest["completion"]["plan_id"], work
        assert fact in work["knowledge"]["items"], work
        current = cli("memory", "model-work", *bound, "--model", model["model_id"])
        checks = {check["check_id"]: check for check in current["checks"]}
        assert checks["name"]["status"] == "satisfied", checks
        assert checks["name"]["answer"] == model["checks"][0]["answer"], checks
        assert checks["deployment"]["status"] == "deferred", checks
        assert checks["deployment"]["model_revision"] == "r2", checks

    check_server(server_args, expected, restarted_session)
    assert (journal.read_bytes(), database.read_bytes()) == committed


def check_server(server_args, tool_names, verify, **options):
    with TemporaryFile() as stderr, subprocess.Popen(
        server_args,
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=stderr,
    ) as server:
        try:
            return exchange(server, tool_names, verify, **options)
        except (AssertionError, OSError, ValueError, subprocess.TimeoutExpired) as error:
            if server.poll() is None:
                server.kill()
            server.wait()
            stderr.seek(0)
            raise AssertionError(f"{error}\nMCP stderr: {stderr.read().decode(errors='replace')}") from error


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scanner", type=Path)
    with TemporaryDirectory(prefix="appsectarium-mcp-smoke-") as directory:
        root = Path(directory).resolve()
        os.environ["MEHSCAN_STATE_HOME"] = str(root / "review-state")
        check(parser.parse_args().scanner.resolve(strict=True), root)
    print("Installed MCP tools and skills passed. Saved review memory survived clean and interrupted server restarts.")
