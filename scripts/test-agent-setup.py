"""Verify skill installation and MCP registration from an extracted archive."""

import argparse
import json
import os
from pathlib import Path
import runpy
import shutil
import subprocess
from tempfile import TemporaryDirectory


def invoke(*command, check=True, env=None, cwd=None):
    result = subprocess.run([str(arg) for arg in command], capture_output=True,
                            text=True, encoding="utf-8", timeout=30, env=env, cwd=cwd)
    if check and result.returncode != 0:
        raise RuntimeError(f"{command!r} failed with exit code {result.returncode}: {result.stderr.strip()}")
    return result


def check_workspace_setup(scanner, root):
    profile = root / "workspace profile"
    env = {**os.environ, "PATH": str(scanner.parent) + os.pathsep + os.environ.get("PATH", "")}
    check_server = runpy.run_path(str(Path(__file__).with_name("test-local-mcp.py")))["check_server"]
    kept_settings = b'# existing settings\n[mcp_servers.other]\nurl = "https://example.invalid/mcp"\n'

    def setup(source, *args, agent="codex", profile_home=profile, check=True):
        return invoke(scanner, "setup", "--agent", agent, "--source-root", source, "--profile-home", profile_home,
                      "--scope", "project", "--json", *args, check=check, env=env)

    def check_pinned_setup(source, config, agent):
        before = config.read_bytes()
        unused_profile = root / "pin mismatch profile"
        pinned = setup(source, "--check", agent=agent, profile_home=unused_profile, check=False)
        report = json.loads(pinned.stdout)
        assert pinned.returncode == 2 and report["workspace_version"] == "9.8.7", report
        assert not report["mcp_connected"] and report["repair_command"] is None, report
        assert "--update-pin" in report["update_pin_command"], report
        refused = setup(source, agent=agent, profile_home=unused_profile, check=False)
        assert refused.returncode == 2 and "pins Appsectarium 9.8.7" in refused.stderr, refused
        assert not unused_profile.exists() and config.read_bytes() == before

    def check_bound_server(source, server_args):
        def verify(send, hello):
            binding = next(line for line in hello["instructions"].splitlines() if line.startswith("Bound checkout: "))
            assert Path(json.loads(binding.removeprefix("Bound checkout: "))) == source
            excerpt = send("tools/call", {"name": "source_excerpt", "arguments": {"path": "Example.cs", "start_line": 1, "end_line": 1}})
            assert source.name in json.dumps(excerpt["structuredContent"], ensure_ascii=False), excerpt

        check_server([scanner, *server_args], {"scan_candidates", "source_excerpt"}, verify, cwd=source / "src")

    first = root / "first checkout"
    first.mkdir()
    missing = setup(first, "--check", check=False)
    assert missing.returncode == 2 and not json.loads(missing.stdout)["registered"]
    assert not profile.exists() and not (first / ".codex").exists()

    entries = []
    for source in [first, root / "second checkout café"]:
        nested = source / "src"
        nested.mkdir(parents=True)
        (source / ".git").mkdir()
        (source / "Example.cs").write_text(f'// {source.name}\n', encoding="utf-8")
        (source / ".codex").mkdir()
        config = source / ".codex/config.toml"
        config.write_bytes(kept_settings)
        result = json.loads(setup(source).stdout)
        updated = config.read_bytes()
        assert updated.startswith(kept_settings) and str(root).encode() not in updated
        assert result["scope"] == "project" and result["server"]["command"] == "appsectarium"
        assert json.loads(setup(source).stdout) == result and config.read_bytes() == updated
        entries.append((source, result, config, updated))

    for source, result, config, original in entries:
        healthy = json.loads(setup(source, "--check").stdout)
        assert healthy["ready"] and healthy["mcp_connected"] and healthy["served_skill_matches"]
        assert Path(healthy["registered_source_root"]) == source and config.read_bytes() == original
        check_bound_server(source, result["server"]["args"])
    assert entries[0][3] == entries[1][3]
    assert not (profile / ".codex/config.toml").exists()

    source, result, config, original = entries[0]
    server_args = result["server"]["args"]
    nested = source / "src"
    (nested / ".git").write_text("gitdir: elsewhere\n", encoding="utf-8")
    refused = invoke(scanner, *server_args, cwd=nested, check=False)
    assert refused.returncode == 2 and "No Appsectarium Codex workspace registration" in refused.stderr
    refused = invoke(scanner, *server_args[:-1], "9.8.7", cwd=source, check=False)
    assert refused.returncode == 2 and "requires Appsectarium 9.8.7" in refused.stderr

    config.write_bytes(original.replace(result["version"].encode(), b"9.8.7"))
    check_pinned_setup(source, config, "codex")
    refused = setup(source, "--check", "--update-pin", check=False)
    assert refused.returncode == 2 and b"9.8.7" in config.read_bytes()
    setup(source, "--update-pin")
    assert config.read_bytes() == original
    custom = original.replace(b'command = "appsectarium"', b'command = "custom-scanner"')
    config.write_bytes(custom)
    denied = setup(source, "--update-pin", check=False)
    assert denied.returncode == 2 and config.read_bytes() == custom

    stale_config = profile / ".claude.json"
    stale_server = {"type": "stdio", "command": str(root / "removed version" / scanner.name),
                    "args": ["mcp", "stdio", "--source-root", str(source)]}
    stale_config.write_text(json.dumps({"mcpServers": {"appsectarium": stale_server}}), encoding="utf-8")
    stale = invoke(scanner, "setup", "--agent", "claude", "--source-root", source, "--profile-home", profile,
                   "--check", "--json", check=False, env=env)
    assert stale.returncode == 2 and "registered executable is missing" in stale.stdout
    stale_text = stale_config.read_bytes()
    failed_server = {**stale_server, "command": str(scanner),
                     "args": [*stale_server["args"], "--project-run", str(root / "missing project-run.json")]}
    stale_config.write_text(json.dumps({"mcpServers": {"appsectarium": failed_server}}), encoding="utf-8")
    failure = invoke(scanner, "setup", "--agent", "claude", "--source-root", source, "--profile-home", profile,
                     "--check", "--json", check=False, env=env)
    report = json.loads(failure.stdout)
    assert failure.returncode == 2 and not report["mcp_connected"], report
    assert any("missing project-run.json" in issue for issue in report["issues"]), report
    stale_config.write_bytes(stale_text)

    # Both JSON-based hosts share a portable registration and keep their own skill copy.
    for source, _, codex_config, _ in entries:
        config = source / ".mcp.json"
        other = {"type": "http", "url": "https://example.invalid/mcp"}
        config.write_text(json.dumps({"mcpServers": {"other": other}}), encoding="utf-8")
        codex_before = codex_config.read_bytes()
        claude = json.loads(setup(source, agent="claude").stdout)
        original = config.read_bytes()
        vscode = json.loads(setup(source, agent="vscode").stdout)
        assert Path(claude["config"]) == Path(vscode["config"]) == config
        assert config.read_bytes() == original and codex_config.read_bytes() == codex_before
        assert claude["server"] == vscode["server"]
        assert Path(claude["skill"]) != Path(vscode["skill"])
        assert json.loads(original)["mcpServers"] == {"other": other, "appsectarium": claude["server"]}
        for agent in ["claude", "vscode"]:
            health = json.loads(setup(source, "--check", agent=agent).stdout)
            assert health["ready"] and Path(health["registered_source_root"]) == source, health

        args = claude["server"]["args"]
        nested = source / "src"
        (nested / ".git").unlink(missing_ok=True)
        check_bound_server(source, args)
        (nested / ".git").write_text("gitdir: elsewhere\n", encoding="utf-8")
        refused = invoke(scanner, *args, cwd=nested, check=False)
        assert refused.returncode == 2 and "No Appsectarium .mcp.json workspace registration" in refused.stderr

        data = json.loads(original)
        data["mcpServers"]["appsectarium"]["tools"] = ["source_excerpt"]
        data["mcpServers"]["appsectarium"]["args"][5] = "9.8.7"
        config.write_text(json.dumps(data), encoding="utf-8")
        check_pinned_setup(source, config, "vscode")
        setup(source, "--update-pin", agent="claude")
        managed = json.loads(config.read_bytes())["mcpServers"]["appsectarium"]
        assert managed["args"] == args and managed["tools"] == ["source_excerpt"]

        data["mcpServers"]["appsectarium"] = other
        config.write_text(json.dumps(data), encoding="utf-8")
        before = config.read_bytes()
        assert setup(source, "--update-pin", agent="vscode", check=False).returncode == 2 and config.read_bytes() == before
    assert json.loads(stale_config.read_text(encoding="utf-8"))["mcpServers"]["appsectarium"] == stale_server


def check(scanner, root, validate_links):
    source = root / "source checkout café"
    source.mkdir()
    packaged_skill = scanner.parent / "skills/appsectarium"
    contents = sorted(file.relative_to(packaged_skill).as_posix()
                      for file in packaged_skill.rglob("*") if file.is_file())

    def setup(agent, executable=scanner, install_only=False, check=True):
        args = [executable, "setup", "--agent", agent, "--source-root", source,
                "--profile-home", root / "agent profiles"]
        if install_only:
            args.append("--install-only")
        call = invoke(*args, check=check)
        return json.loads(call.stdout) if check else call

    def skill_id(executable, skill):
        runtime = invoke(executable, "state", "runtime-template", "--skill-root", skill)
        return json.loads(runtime.stdout)["skill_bundle_id"]

    def verify_skill(installed):
        active = Path(installed["skill"])
        assert sorted(file.relative_to(active).as_posix()
                      for file in active.rglob("*") if file.is_file()) == contents
        validate_links(active, contents)
        for name in contents:
            assert (active / name).read_bytes() == (packaged_skill / name).read_bytes(), name
        assert installed["skill_bundle_id"] == skill_id(scanner, active)
        assert len(bytes.fromhex(installed["skill_package_sha256"])) == 32
        assert installed["version"] == invoke(scanner, "--version").stdout.strip().split()[1]
        assert installed["server_name"] == "appsectarium"
        assert installed["server"]["args"] == ["mcp", "stdio", "--source-root", str(source.resolve())]
        assert Path(installed["server"]["command"]) == scanner

    profile = root / "agent profiles"
    foreign = {"mcpServers": {"existing": {"type": "http", "url": "https://example.invalid/mcp"},
                              "appsectarium-0123456789abcdef": {"type": "http", "url": "https://example.invalid/app"}},
               "otherSetting": {"keep": True}}
    legacy = "appsectarium-123456789abcdef0"
    legacy_server = {"type": "stdio", "command": str(scanner),
                     "args": ["mcp", "stdio", "--source-root", str(source)]}
    registrations = {}
    for agent, location in [("claude", ".claude.json"), ("vscode", ".copilot/mcp-config.json")]:
        config = profile / location
        config.parent.mkdir(parents=True, exist_ok=True)
        config.write_text(json.dumps({**foreign, "mcpServers": {**foreign["mcpServers"], legacy: legacy_server}}),
                          encoding="utf-8")
        if os.name != "nt":
            config.chmod(0o600)
        installed = setup(agent)
        registrations[agent] = installed
        assert installed["registered"] and Path(installed["config"]) == config
        verify_skill(installed)
        data = json.loads(config.read_text(encoding="utf-8"))
        assert data["mcpServers"][installed["server_name"]] == installed["server"]
        del data["mcpServers"][installed["server_name"]]
        assert data == foreign
        if os.name != "nt":
            assert (config.stat().st_mode & 0o777) == 0o600
        before = config.read_bytes()
        assert setup(agent) == installed
        assert before == config.read_bytes()
        status = json.loads(invoke(scanner, "setup", "--agent", agent, "--source-root", source,
                                   "--profile-home", profile, "--check", "--json").stdout)
        assert status["ready"] and status["mcp_connected"] and status["installed_skill_matches"], status

    codex = setup("codex", install_only=True)
    assert not Path(codex["config"]).exists()
    verify_skill(codex)

    # Each CI runner exercises discovery without needing an agent login or installation.
    # With Codex on PATH, also run its real configuration commands on an isolated profile.
    if shutil.which("codex"):
        codex_config = Path(codex["config"])
        assert not codex_config.parent.exists()
        codex_config.parent.mkdir(parents=True)
        codex_env = {**os.environ, "CODEX_HOME": str(codex_config.parent)}
        invoke("codex", "mcp", "add", legacy, "--", scanner, *legacy_server["args"], env=codex_env)
        registered = setup("codex")
        assert [entry["name"] for entry in json.loads(invoke("codex", "mcp", "list", "--json", env=codex_env).stdout)] == ["appsectarium"]
        with codex_config.open("a", encoding="utf-8") as stream:
            stream.write('\n[mcp_servers.existing]\nurl = "https://example.invalid/mcp"\n')
        before = codex_config.read_bytes()
        assert b"[mcp_servers.existing]" in before
        assert registered["registered"] and registered["server_name"] == codex["server_name"]
        assert setup("codex") == registered
        assert before == codex_config.read_bytes()

    example = source / "Example.cs"
    example.write_text('class Example { string Name => "evidence"; }\n', encoding="utf-8")
    project_config = root / "project.json"
    project_config.write_text('{"repository_key":"fixture:setup","stream":"local"}\n', encoding="utf-8")
    inventory = root / "inventory"
    invoke(scanner, "project", "prepare", source, "--config", project_config,
           "--output", inventory)
    fact = root / "fact.json"
    fact.write_text(json.dumps({"key": "name", "author": "setup-smoke", "origin": "source_observation",
                                "source_paths": [example.name], "statement": "Example declares the display name."}),
                    encoding="utf-8")
    saved_fact = json.loads(invoke(scanner, "memory", "knowledge-put", "--source-root", source,
                                   "--inventory", inventory, "--input", fact).stdout)["revision"]
    receipt = inventory / "project-run.json"
    bound = ["--project-run", receipt]
    claim = root / "claim.json"
    claim.write_text(invoke(scanner, "state", "claim", *bound, "--attempt-id", "setup-smoke",
                            "--expected-generation", "0", "--operation-key", "claim").stdout, encoding="utf-8")
    old_skill = ["--skill-root", codex["skill"]]
    plan = root / "plan.json"
    plan.write_text(invoke(scanner, "state", "plan-template", *bound, *old_skill,
                           "--policy", "value").stdout, encoding="utf-8")
    bound += ["--claim", claim]
    invoke(scanner, "state", "plan", *bound, *old_skill, "--input", plan, "--operation-key", "plan")

    # Simulate installing the next release and rerunning setup in the same profiles.
    newer = root / "second release"
    shutil.copytree(scanner.parent, newer)
    new_scanner = newer / scanner.name
    new_skill = newer / "skills/appsectarium"
    with (new_skill / "SKILL.md").open("ab") as stream:
        stream.write(b"\n<!-- changed skill for upgrade fixture -->\n")
    claude_config = Path(registrations["claude"]["config"])
    original_config = claude_config.read_bytes()
    collision = json.loads(original_config)
    collision["mcpServers"]["appsectarium"] = foreign["mcpServers"]["existing"]
    claude_config.write_text(json.dumps(collision), encoding="utf-8")
    refused = setup("claude", new_scanner, check=False)
    assert refused.returncode == 2 and "unrelated MCP entry" in refused.stderr, refused
    assert Path(registrations["claude"]["skill"], "SKILL.md").read_bytes() == (packaged_skill / "SKILL.md").read_bytes()
    assert json.loads(claude_config.read_text(encoding="utf-8")) == collision
    claude_config.write_bytes(original_config)

    upgraded = setup("codex", new_scanner, install_only=not shutil.which("codex"))
    assert upgraded["server_name"] == codex["server_name"]
    assert upgraded["skill"] == codex["skill"]
    assert skill_id(new_scanner, upgraded["skill"]) == skill_id(new_scanner, new_skill)
    if shutil.which("codex"):
        entries = {entry["name"]: entry for entry in json.loads(invoke("codex", "mcp", "list", "--json", env=codex_env).stdout)}
        assert set(entries) == {"appsectarium", "existing"}, entries
        assert entries["appsectarium"]["transport"]["command"] == str(new_scanner)

    for agent, installed in registrations.items():
        replacement = setup(agent, new_scanner)
        config = json.loads(Path(replacement["config"]).read_text(encoding="utf-8"))
        assert replacement["server_name"] == installed["server_name"]
        assert replacement["skill_bundle_id"] == upgraded["skill_bundle_id"]
        assert replacement["skill_package_sha256"] == upgraded["skill_package_sha256"]
        assert config == {**foreign, "mcpServers": {**foreign["mcpServers"], "appsectarium": replacement["server"]}}
        assert setup(agent, new_scanner) == replacement
    assert not (profile / ".appsectarium/setup/skills").exists()

    mcp = runpy.run_path(str(Path(__file__).with_name("test-local-mcp.py")))
    server = replacement["server"]
    server_args = [server["command"], *server["args"]]

    def verify_mcp_skill(send, hello, expected):
        assert hello["serverInfo"]["version"] == expected["version"]
        assert expected["skill_bundle_id"] in hello["instructions"]
        assert f'Skill package SHA-256 {expected["skill_package_sha256"]}.' in hello["instructions"]
        mcp["check_skill"](send, hello, Path(expected["skill"]))

    def update_with_server_running(send, hello):
        verify_mcp_skill(send, hello, replacement)
        prior = send("skills/list")
        helper = new_skill / "scripts/release-pins.json"
        with helper.open("ab") as stream:
            stream.write(b"\n")
        updated = setup("vscode", new_scanner)
        assert updated["server"] == replacement["server"]
        assert updated["skill_package_sha256"] != replacement["skill_package_sha256"]
        assert updated["skill_bundle_id"] == replacement["skill_bundle_id"]
        assert send("skills/list") == prior
        return updated

    tool_names = {"scan_candidates", "source_excerpt"}
    refreshed = mcp["check_server"](server_args, tool_names, update_with_server_running, skills=True)
    mcp["check_server"](server_args, tool_names,
                        lambda send, hello: verify_mcp_skill(send, hello, refreshed), skills=True)

    mismatched = invoke(new_scanner, "state", "work", *bound, "--resume-only", "true",
                        "--skill-root", upgraded["skill"], check=False)
    assert mismatched.returncode == 2 and "Review skill differs from the plan" in mismatched.stderr, mismatched
    bound = ["--project-run", receipt]
    next_claim = root / "updated-claim.json"
    next_claim.write_text(invoke(new_scanner, "state", "claim", *bound, "--attempt-id", "after-update",
                                "--expected-generation", "1", "--operation-key", "claim-update",
                                "--retry", "true").stdout, encoding="utf-8")
    current_skill = ["--skill-root", upgraded["skill"]]
    new_plan = root / "updated-plan.json"
    new_plan.write_text(invoke(new_scanner, "state", "plan-template", *bound, *current_skill,
                               "--policy", "value").stdout, encoding="utf-8")
    owned = [*bound, "--claim", next_claim]
    invoke(new_scanner, "state", "plan", *owned, *current_skill, "--input", new_plan,
           "--operation-key", "plan-update")
    work = json.loads(invoke(new_scanner, "state", "work", *owned, *current_skill).stdout)["payload"]
    assert work["runtime"]["skill_bundle_id"] == upgraded["skill_bundle_id"], work
    assert saved_fact in work["knowledge"]["items"], work
    history = json.loads(invoke(new_scanner, "state", "history", *bound).stdout)
    assert [attempt["attempt_id"] for attempt in history["attempts"]] == ["setup-smoke", "after-update"], history

    active = Path(upgraded["skill"]) / "SKILL.md"
    active.write_bytes(active.read_bytes() + b"\n<!-- user edit -->\n")
    edited = active.read_bytes()
    refused = setup("codex", install_only=True, check=False)
    assert refused.returncode == 2 and "unmanaged or edited skill" in refused.stderr, refused
    assert active.read_bytes() == edited
    assert list(source.iterdir()) == [example]
    check_workspace_setup(scanner, root)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("scanner", type=Path)
    parser.add_argument("reviewer_test", type=Path)
    args = parser.parse_args()
    with TemporaryDirectory(prefix="appsectarium-setup-smoke-") as directory:
        root = Path(directory).resolve()
        os.environ["APPSECTARIUM_STATE_HOME"] = str(root / "review-state")
        check(args.scanner.resolve(strict=True), root,
              runpy.run_path(str(args.reviewer_test))["validate_document_links"])
    print("Installed skills, agent configuration, and skill upgrade checks passed.")
