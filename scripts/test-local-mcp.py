"""Verify the installed local MCP server against the shell CLI."""

import argparse
import json
import os
from pathlib import Path
from queue import Empty, Queue
import subprocess
from tempfile import TemporaryDirectory, TemporaryFile
from threading import Thread


def exchange(server, expected):
    request_id = 0
    lines = Queue()

    def read_output():
        for line in server.stdout:
            lines.put(line)
        lines.put(None)

    Thread(target=read_output, daemon=True).start()

    def send(method, params=None, notification=False):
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
                assert response.get("error") is None, response
                return response["result"]

    hello = send("initialize", {
        "protocolVersion": "2025-11-25",
        "capabilities": {},
        "clientInfo": {"name": "appsectarium-package-smoke", "version": "1"},
    })
    assert hello["serverInfo"]["name"] == "appsectarium", hello
    send("notifications/initialized", notification=True)
    listed = send("tools/list")
    assert {tool["name"] for tool in listed["tools"]} == set(expected), listed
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
    server.stdin.close()
    assert server.wait(timeout=10) == 0, "MCP shutdown failed"
    assert lines.get(timeout=10) is None, "MCP wrote surplus data on shutdown"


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
    with TemporaryFile() as stderr, subprocess.Popen(
        [str(scanner), "mcp", "stdio", "--source-root", str(source), "--project-run", str(project)],
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=stderr,
    ) as server:
        try:
            exchange(server, expected)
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
    print("Installed MCP scan, source excerpt, and review status match the shell CLI.")
