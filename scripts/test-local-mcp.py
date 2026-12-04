"""Verify the installed local MCP server against the shell CLI."""

import argparse
import asyncio
import json
from pathlib import Path
import subprocess
from tempfile import TemporaryDirectory


async def exchange(scanner, source, project, expected):
    server = await asyncio.create_subprocess_exec(
        str(scanner), "mcp", "stdio", "--source-root", str(source), "--project-run", str(project),
        stdin=asyncio.subprocess.PIPE, stdout=asyncio.subprocess.PIPE, stderr=asyncio.subprocess.PIPE,
        limit=2 * 1024 * 1024,
    )
    request_id = 0

    async def send(method, params=None, notification=False):
        nonlocal request_id
        message = {"jsonrpc": "2.0", "method": method}
        if params is not None:
            message["params"] = params
        if not notification:
            request_id += 1
            message["id"] = request_id
        server.stdin.write((json.dumps(message) + "\n").encode())
        await server.stdin.drain()
        if notification:
            return None
        while line := await asyncio.wait_for(server.stdout.readline(), timeout=30):
            response = json.loads(line)
            if response.get("id") == request_id:
                assert response.get("error") is None, response
                return response["result"]
        raise AssertionError(f"MCP server closed before replying to {method}")

    try:
        hello = await send("initialize", {
            "protocolVersion": "2025-11-25",
            "capabilities": {},
            "clientInfo": {"name": "appsectarium-package-smoke", "version": "1"},
        })
        assert hello["serverInfo"]["name"] == "appsectarium", hello
        await send("notifications/initialized", notification=True)
        listed = await send("tools/list")
        assert {tool["name"] for tool in listed["tools"]} == set(expected), listed
        for name, (arguments, result) in expected.items():
            actual = await send("tools/call", {"name": name, "arguments": arguments})
            assert actual.get("isError") is not True, actual
            assert actual["structuredContent"] == result, (name, actual)
        invalid = await send("tools/call", {"name": "source_excerpt", "arguments": {
            "path": "../outside.cs", "start_line": 1, "end_line": 1,
        }})
        assert invalid.get("isError") is True, invalid
        invalid = await send("tools/call", {"name": "scan_candidates", "arguments": {"include_tests": "false"}})
        assert invalid.get("isError") is True, invalid
        server.stdin.close()
        await asyncio.wait_for(server.wait(), timeout=10)
        assert server.returncode == 0, (await server.stderr.read()).decode()
    finally:
        if server.returncode is None:
            server.kill()
            await server.wait()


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
    asyncio.run(exchange(scanner, source, project, expected))


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scanner", type=Path)
    with TemporaryDirectory(prefix="appsectarium-mcp-smoke-") as directory:
        check(parser.parse_args().scanner.resolve(strict=True), Path(directory))
    print("Installed MCP scan, source excerpt, and review status match the shell CLI.")
