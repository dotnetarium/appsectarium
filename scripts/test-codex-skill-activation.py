"""Check what Codex places in a model request with filesystem and MCP skills."""

import argparse
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
import json
import os
from pathlib import Path
from queue import Queue
import shutil
import subprocess
from tempfile import TemporaryDirectory, TemporaryFile
from threading import Thread


SKILL = Path("skills/appsectarium/SKILL.md")
SKILL_URI = "skill://appsectarium/SKILL.md"
SKILL_SOURCES = ("installed", "mcp", "workspace")
NAMED_PROMPT = "Use $appsectarium for this activation fixture and reply in one line."


def marker(source, part):
    return f"APPSECTARIUM_FIXTURE_{source.upper()}_{part.upper()}"


def write_skill(path, source):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(
        f"---\nname: appsectarium\ndescription: {marker(source, 'description')}\n---\n\n"
        f"The activation marker is {marker(source, 'body')}.\n", encoding="utf-8")


def invoke(command, env, checkout):
    result = subprocess.run(command, cwd=checkout, env=env, stdin=subprocess.DEVNULL,
                            capture_output=True, text=True, encoding="utf-8", timeout=45)
    if result.returncode != 0:
        raise RuntimeError(f"{command[0]} exited with {result.returncode}\n{result.stdout}\n{result.stderr}")
    return result.stdout


def mock_model(requests, tool_calls):
    class Responses(BaseHTTPRequestHandler):
        def do_POST(self):
            if self.path != "/v1/responses":
                self.send_error(404)
                return
            request = json.loads(self.rfile.read(int(self.headers["Content-Length"])))
            requests.append(request)
            item = tool_calls.pop() if tool_calls else {
                "id": "msg_fixture", "type": "message", "role": "assistant", "status": "completed",
                "content": [{"type": "output_text", "text": "Activation fixture completed.", "annotations": []}],
            }
            response = {"id": f"resp_{len(requests)}", "object": "response",
                        "model": request["model"], "created_at": 0, "status": "in_progress", "output": []}
            usage = {"input_tokens": 1, "output_tokens": 1, "total_tokens": 2,
                     "input_tokens_details": {"cached_tokens": 0}, "output_tokens_details": {"reasoning_tokens": 0}}
            self.send_response(200)
            self.send_header("Content-Type", "text/event-stream")
            self.send_header("Connection", "close")
            self.end_headers()
            for event in (
                {"type": "response.created", "response": response},
                {"type": "response.output_item.done", "output_index": 0, "item": item},
                {"type": "response.completed",
                 "response": {**response, "status": "completed", "output": [item], "usage": usage}},
            ):
                self.wfile.write(f"data: {json.dumps(event)}\n\n".encode())

        def log_message(self, *args):
            pass

    return ThreadingHTTPServer(("127.0.0.1", 0), Responses)


def select_skill_file(codex, env, checkout, path):
    with TemporaryFile(mode="w+t", encoding="utf-8") as log, subprocess.Popen(
        [codex, "app-server", "--disable", "mcp_lazy_stdio_startup"], cwd=checkout, env=env,
        stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=log, text=True, encoding="utf-8",
    ) as app:
        events = Queue()

        def read_output():
            for line in app.stdout:
                events.put(json.loads(line))
            events.put(None)

        Thread(target=read_output, daemon=True).start()
        request_id = 0

        def receive():
            event = events.get(timeout=25)
            if event is None:
                log.seek(0)
                raise RuntimeError(f"Codex app server closed unexpectedly\n{log.read()}")
            return event

        def send(method, params=None):
            nonlocal request_id
            message = {"method": method, "params": params or {}}
            if method != "initialized":
                request_id += 1
                message["id"] = request_id
            app.stdin.write(json.dumps(message) + "\n")
            app.stdin.flush()
            if method == "initialized":
                return None
            while True:
                event = receive()
                if event.get("id") == request_id:
                    assert "error" not in event, event
                    return event["result"]

        try:
            send("initialize", {"clientInfo": {"name": "appsectarium-activation-test", "version": "1"}, "capabilities": {}})
            send("initialized")
            thread = send("thread/start", {"cwd": str(checkout), "ephemeral": True})["thread"]
            send("turn/start", {"threadId": thread["id"], "input": [
                {"type": "text", "text": "Use the attached skill in this activation fixture.", "text_elements": []},
                {"type": "skill", "name": "appsectarium", "path": str(path)},
            ]})
            while True:
                event = receive()
                if event.get("method") == "turn/completed":
                    assert event["params"]["turn"]["status"] == "completed", event
                    break
        finally:
            app.stdin.close()
            try:
                app.wait(timeout=5)
            except subprocess.TimeoutExpired:
                app.kill()
                app.wait(timeout=5)


def check_case(root, scanner, codex, endpoint, requests, tool_calls, scenario, expected, *,
               installed=True, mcp=True, duplicate=False, selected=None, fetch_resource=False,
               prompt=NAMED_PROMPT, eager=False):
    case = root / scenario
    checkout = case / "checkout"
    profile = case / "profile"
    codex_home = profile / ".codex"
    codex_home.mkdir(parents=True)
    checkout.mkdir()
    passing_environment = {"PATH", "LANG", "LC_ALL", "LC_CTYPE", "SYSTEMROOT", "WINDIR", "TEMP", "TMP"}
    env = {key: value for key, value in os.environ.items() if key.upper() in passing_environment}
    env.update(HOME=str(profile), USERPROFILE=str(profile), CODEX_HOME=str(codex_home))
    invoke(["git", "init", "--quiet"], env, checkout)
    (codex_home / "config.toml").write_text(f"""\
model = "gpt-5.1-codex"
model_provider = "activation_fixture"
approval_policy = "never"
sandbox_mode = "read-only"

[model_providers.activation_fixture]
name = "Appsectarium activation fixture"
base_url = "{endpoint}"
wire_api = "responses"
supports_websockets = false
requires_openai_auth = false
request_max_retries = 0
stream_max_retries = 0
""", encoding="utf-8")

    if mcp and installed:
        invoke([scanner, "setup", "--agent", "codex", "--source-root", checkout], env, checkout)
    elif mcp:
        invoke([codex, "mcp", "add", "appsectarium", "--", scanner, "mcp", "stdio", "--source-root", checkout],
               env, checkout)
    user_skill = profile / ".agents" / SKILL
    workspace_skill = checkout / ".agents" / SKILL
    if installed:
        write_skill(user_skill, "installed")
    if duplicate:
        write_skill(workspace_skill, "workspace")
    if fetch_resource:
        tool_calls.append({"id": "fc_fixture", "type": "function_call", "name": "read_mcp_resource",
                           "call_id": "call_fixture", "arguments": json.dumps({"server": "appsectarium", "uri": SKILL_URI}),
                           "status": "completed"})

    first = len(requests)
    if selected:
        select_skill_file(codex, env, checkout, user_skill if selected == "installed" else workspace_skill)
    else:
        args = [codex, "exec", "--ephemeral", "--json", "-C", checkout]
        if eager:
            args += ["--disable", "mcp_lazy_stdio_startup"]
        invoke([*args, prompt], env, checkout)

    captured = requests[first:]
    assert len(captured) == (2 if fetch_resource else 1), (scenario, len(captured))
    request = captured[0]
    content = json.dumps([request.get("instructions"), request["input"]])
    loaded = [source for source in SKILL_SOURCES if marker(source, "body") in content]
    descriptions = [source for source in SKILL_SOURCES if marker(source, "description") in content]
    assert loaded == expected, (scenario, loaded, expected)
    assert descriptions == (["installed", "workspace"] if duplicate else ["installed"] if installed else []), (
        scenario, descriptions)
    if mcp:
        assert "mcp__appsectarium" in json.dumps(request["tools"]), scenario
    if fetch_resource:
        tool_results = [item for item in captured[1]["input"] if item.get("type") == "function_call_output"]
        assert any(marker("mcp", "body") in json.dumps(item) for item in tool_results), scenario
    resource_note = ", followed by the MCP resource result" if fetch_resource else ""
    print(f"{scenario}: {', '.join(loaded) or 'no skill body'}{resource_note}", flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scanner", type=Path, help="Appsectarium executable from the complete extracted package")
    args = parser.parse_args()
    scanner = args.scanner.resolve(strict=True)
    codex = shutil.which("codex")
    if not codex:
        parser.error("Codex must be on PATH")
    if not (scanner.parent / SKILL).is_file():
        parser.error("the extracted package must include the Appsectarium skill")
    print(subprocess.check_output([codex, "--version"], text=True).strip())

    with TemporaryDirectory(prefix="appsectarium-codex-activation-") as directory:
        root = Path(directory).resolve()
        package = root / "package"
        shutil.copytree(scanner.parent, package)
        write_skill(package / SKILL, "mcp")
        requests, tool_calls = [], []
        with mock_model(requests, tool_calls) as server:
            Thread(target=server.serve_forever, daemon=True).start()
            def check(scenario, expected, **options):
                check_case(root, package / scanner.name, codex, f"http://127.0.0.1:{server.server_port}/v1",
                           requests, tool_calls, scenario, expected, **options)

            try:
                check("Filesystem only", ["installed"], mcp=False)
                check("Both configured, no selection", [], prompt="Reply with a greeting without using tools.", eager=True)
                check("Both configured, named selection", ["installed"])
                check("Both configured, named selection with eager MCP startup", ["installed"], eager=True)
                check("MCP only, named selection", [], installed=False, eager=True)
                check("MCP with duplicate filesystem skills, named selection", [], duplicate=True, eager=True)
                check("Both configured, explicit MCP resource read", ["installed"], fetch_resource=True)
                check("Duplicate filesystem skills, installed path selected", ["installed"], duplicate=True, selected="installed")
                check("Duplicate filesystem skills, workspace path selected", ["workspace"], duplicate=True, selected="workspace")
            finally:
                server.shutdown()


if __name__ == "__main__":
    main()
