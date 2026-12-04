"""Verify CLI parity and on-demand skill retrieval from the installed MCP server."""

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


def exchange(server, expected, skill=None):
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
        "capabilities": {"extensions": {SKILLS_EXTENSION: {}}} if skill else {},
        "clientInfo": {"name": "appsectarium-package-smoke", "version": "1"},
    })
    assert hello["serverInfo"]["name"] == "appsectarium", hello
    send("notifications/initialized", notification=True)
    listed = send("tools/list")
    assert {tool["name"] for tool in listed["tools"]} == set(expected), listed
    if skill:
        check_skill(send, hello, skill)
    else:
        check_tools(send, expected)
    server.stdin.close()
    assert server.wait(timeout=10) == 0, "MCP shutdown failed"
    assert lines.get(timeout=10) is None, "MCP wrote surplus data on shutdown"


def check_tools(send, expected):
    for name, (arguments, result) in expected.items():
        actual = send("tools/call", {"name": name, "arguments": arguments})
        assert actual.get("isError") is not True, actual
        assert actual["structuredContent"] == result, (name, actual)
    invalid = send("tools/call", {"name": "source_excerpt", "arguments": {
        "path": "../outside.cs", "start_line": 1, "end_line": 1,
    }})
    assert invalid.get("isError") is True, invalid
    invalid = send("tools/call", {"name": "scan_candidates", "arguments": {"include_tests": "false"}})
    assert invalid.get("isError") is True, invalid


def check(scanner, root):
    source = root / "source"
    source.mkdir()
    example = source / "Example.cs"
    example.write_text('class Example { string Name => "before"; }\n', encoding="utf-8")

    def git(*arguments):
        subprocess.run(["git", "-C", str(source), "-c", "commit.gpgsign=false",
                        "-c", "core.hooksPath=", *arguments], check=True, capture_output=True, timeout=20)

    def cli(*arguments):
        call = subprocess.run([str(scanner), *map(str, arguments)], check=True, capture_output=True, timeout=30)
        return json.loads(call.stdout)

    git("init", "--quiet")
    git("add", "Example.cs")
    git("-c", "user.name=Appsectarium", "-c", "user.email=smoke@example.invalid",
        "commit", "--quiet", "-m", "Source baseline")
    example.write_text('class Example { string Name => "after"; }\n', encoding="utf-8")
    config = root / "project.json"
    config.write_text('{"repository_key":"fixture:mcp","stream":"local"}\n', encoding="utf-8")
    inventory = root / "inventory"
    cli("project", "prepare", source, "--config", config, "--output", inventory, "--memory-mode", "temporary")
    project = inventory / "project-run.json"
    cli("state", "claim", "--project-run", project, "--attempt-id", "mcp-smoke",
        "--expected-generation", "0", "--operation-key", "mcp-smoke-claim")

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
    server_args = [str(scanner), "mcp", "stdio", "--source-root", str(source), "--project-run", str(project)]
    for skill in [None, scanner.parent / "skills/mehscan-security"]:
        check_server(server_args, expected, skill)


def check_server(server_args, expected, skill):
    with TemporaryFile() as stderr, subprocess.Popen(
        server_args,
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=stderr,
    ) as server:
        try:
            exchange(server, expected, skill)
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
    print("Installed MCP tools match the shell CLI and Skills over MCP serves the packaged skill on demand.")
